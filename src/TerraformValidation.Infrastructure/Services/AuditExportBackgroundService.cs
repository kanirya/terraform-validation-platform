using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Background hosted service that delivers pending audit export batches to their configured
/// destinations, following the same scoped-dependency polling pattern as
/// <see cref="DriftDetectionBackgroundService"/>.
///
/// Failed deliveries are retried up to <see cref="MaxRetries"/> times with exponential backoff
/// (1s, 2s, 4s, 8s, 16s). Once all retries are exhausted the batch is moved to the dead-letter
/// queue (status <see cref="DeadLetterStatus"/>) and the destination organization's admins are
/// notified (Requirements 23.6, 23.7).
/// </summary>
public class AuditExportBackgroundService : BackgroundService
{
    /// <summary>Maximum number of retry attempts made after the initial delivery attempt fails.</summary>
    public const int MaxRetries = 5;

    /// <summary>
    /// Terminal batch status representing the dead-letter queue. Batches in this state have
    /// exhausted every retry and are surfaced via <see cref="IAuditExportBatchRepository.GetFailedAsync"/>.
    /// </summary>
    public const string DeadLetterStatus = "failed";

    private static readonly TimeSpan BatchInterval = TimeSpan.FromSeconds(60);

    private const string WorkerName = nameof(AuditExportBackgroundService);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AuditExportBackgroundService> _logger;
    private readonly PlatformMetrics? _metrics;

    public AuditExportBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<AuditExportBackgroundService> logger,
        PlatformMetrics? metrics = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _metrics = metrics;
    }

    /// <summary>
    /// Calculates the exponential backoff delay applied before retry number
    /// <paramref name="retryNumber"/>. The delay is 2^(retryNumber-1) seconds, producing the
    /// sequence 1s, 2s, 4s, 8s, 16s for retries 1 through 5 (Requirement 23.6, Property 17).
    /// </summary>
    public static TimeSpan CalculateRetryDelay(int retryNumber)
    {
        if (retryNumber < 1) retryNumber = 1;
        return TimeSpan.FromSeconds(Math.Pow(2, retryNumber - 1));
    }

    /// <summary>
    /// Records a failed delivery attempt on <paramref name="batch"/> and returns whether the batch
    /// has now been moved to the dead-letter queue. The retry counter is incremented on every
    /// failure; once it exceeds <see cref="MaxRetries"/> (i.e. all 5 retries following the initial
    /// attempt have been exhausted) the batch is marked <see cref="DeadLetterStatus"/>. Otherwise
    /// the batch stays pending and its <see cref="AuditExportBatch.NextRetryAt"/> is scheduled using
    /// the exponential backoff delay for the upcoming retry number (Requirements 23.6, 23.7).
    /// </summary>
    public static bool ApplyDeliveryFailure(AuditExportBatch batch, string? errorMessage, DateTime now)
    {
        batch.RetryCount++;
        batch.ErrorMessage = errorMessage;

        if (batch.RetryCount > MaxRetries)
        {
            // All retries exhausted: move to the dead-letter queue.
            batch.Status = DeadLetterStatus;
            batch.NextRetryAt = null;
            return true;
        }

        // Keep the batch pending and defer the next attempt by the backoff delay for this retry.
        batch.Status = "pending";
        batch.NextRetryAt = now + CalculateRetryDelay(batch.RetryCount);
        return false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("AuditExport background service starting");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                await ProcessPendingBatchesAsync(scope.ServiceProvider, DateTime.UtcNow, stoppingToken);
                // Unit of work completed successfully (Requirement 2.3).
                _metrics?.RecordWorkerOutcome(WorkerName, success: true);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Audit export background service error");
                _metrics?.RecordWorkerOutcome(WorkerName, success: false);
            }

            try
            {
                await Task.Delay(BatchInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Delivers every pending batch that is due for an attempt. A batch is due when it has no
    /// scheduled retry time or that time has elapsed relative to <paramref name="now"/>. On success
    /// the batch is marked delivered; on failure the retry/dead-letter transition in
    /// <see cref="ApplyDeliveryFailure"/> is applied and org admins are notified once the batch is
    /// dead-lettered. Dependencies are resolved from <paramref name="services"/> so the method can
    /// be exercised directly.
    /// </summary>
    internal async Task ProcessPendingBatchesAsync(IServiceProvider services, DateTime now, CancellationToken ct)
    {
        var batchRepo = services.GetRequiredService<IAuditExportBatchRepository>();
        var destRepo = services.GetRequiredService<IExportDestinationRepository>();
        var handlers = services.GetRequiredService<IEnumerable<IExportDestinationHandler>>();
        var auditRepo = services.GetRequiredService<IAuditRepository>();
        var notifications = services.GetRequiredService<INotificationService>();

        var pending = await batchRepo.GetPendingAsync(ct);
        foreach (var batch in pending)
        {
            // Honor the exponential backoff window: skip batches not yet eligible for retry.
            if (batch.NextRetryAt is { } next && next > now) continue;

            var dest = await destRepo.GetByIdAsync(batch.DestinationId, ct);
            if (dest is null) continue;

            var handler = handlers.FirstOrDefault(h => h.DestinationType == dest.DestinationType);
            if (handler is null) continue;

            // A batch is delivered on behalf of exactly one organization (the destination's owner),
            // and the entries it carries come from the org-scoped audit table. The worker has no
            // request and therefore no org claim, so the org context is set explicitly for the whole
            // unit of work before that access (Requirement 10.3).
            using (OrgContextScope.ForOrNone(dest.OrganizationId))
            {
                try
                {
                    var entries = await auditRepo.GetRecentAsync(batch.EventCount, ct);
                    await handler.DeliverBatchAsync(dest, batch, entries, ct);

                    batch.Status = "delivered";
                    batch.DeliveredAt = now;
                    batch.NextRetryAt = null;
                    batch.ErrorMessage = null;
                }
                catch (Exception ex)
                {
                    var deadLettered = ApplyDeliveryFailure(batch, ex.Message, now);
                    if (deadLettered)
                    {
                        _logger.LogError(ex, "Audit export batch {BatchId} moved to dead-letter queue after {MaxRetries} retries", batch.Id, MaxRetries);
                        await NotifyPermanentFailureAsync(notifications, dest, batch, ct);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Audit export batch {BatchId} delivery failed (retry {Retry}/{Max}); next attempt scheduled for {NextRetryAt:o}",
                            batch.Id, batch.RetryCount, MaxRetries, batch.NextRetryAt);
                    }
                }

                await batchRepo.UpdateAsync(batch, ct);
            }
        }
    }

    /// <summary>
    /// Sends a notification to the destination organization's admins when a batch is permanently
    /// dead-lettered. Notification failures are logged but never abort batch processing
    /// (Requirement 23.7).
    /// </summary>
    private async Task NotifyPermanentFailureAsync(INotificationService notifications, ExportDestination dest, AuditExportBatch batch, CancellationToken ct)
    {
        try
        {
            await notifications.CreateNotificationsForEventAsync(new NotificationEvent(
                EventType: "audit.export_failed",
                Title: "Audit log export failed",
                Message: $"Export batch {batch.Id} to destination '{dest.Name}' failed after {MaxRetries} retries " +
                         "and was moved to the dead-letter queue.",
                ResourceType: "export_destination",
                ResourceId: dest.Id,
                WorkspaceId: null,
                OrganizationId: dest.OrganizationId), ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to notify org admins about dead-lettered audit export batch {BatchId}", batch.Id);
        }
    }
}
