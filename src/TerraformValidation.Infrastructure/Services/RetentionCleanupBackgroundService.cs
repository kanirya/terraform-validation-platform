using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Periodically enforces audit log retention policies (Requirement 24) by deleting expired
/// audit entries from the platform database. Follows the existing
/// <see cref="DriftDetectionBackgroundService"/> pattern: a hosted service that resolves a scoped
/// service and runs on a fixed interval.
/// </summary>
public class RetentionCleanupBackgroundService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private const string WorkerName = nameof(RetentionCleanupBackgroundService);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RetentionCleanupBackgroundService> _logger;
    private readonly PlatformMetrics? _metrics;

    public RetentionCleanupBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<RetentionCleanupBackgroundService> logger,
        PlatformMetrics? metrics = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _metrics = metrics;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Retention cleanup background service starting");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var cleanup = scope.ServiceProvider.GetRequiredService<IRetentionCleanupService>();
                await cleanup.RunCleanupAsync(stoppingToken);
                // Unit of work completed successfully (Requirement 2.3).
                _metrics?.RecordWorkerOutcome(WorkerName, success: true);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in retention cleanup background service");
                _metrics?.RecordWorkerOutcome(WorkerName, success: false);
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
