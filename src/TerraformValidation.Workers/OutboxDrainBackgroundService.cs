using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Workers;

/// <summary>
/// Drains the durable transactional outbox: claims a bounded batch of due pending messages,
/// dispatches each to the <see cref="IOutboxMessageHandler"/> registered for its
/// <see cref="OutboxMessage.EventType"/>, then marks the message delivered or applies the failure
/// policy (exponential backoff, dead-letter once the retry budget is exhausted)
/// (Requirements 6.3, 6.4).
///
/// <para>
/// Follows the existing scoped-polling <see cref="BackgroundService"/> pattern: every pass creates
/// a fresh <see cref="IServiceScope"/> so the scoped <see cref="IOutboxDrainer"/> (and its
/// <c>DbContext</c>) is not shared across passes. Undelivered rows stay in <c>outbox_messages</c>,
/// so a restart simply resumes claiming them on the next pass (Requirement 6.3).
/// </para>
///
/// <para>
/// <b>Trace/correlation propagation.</b> Each message is handled inside a
/// <see cref="CorrelationContext.BeginScope"/> for the record's <c>Correlation_Id</c>, so consumer
/// log entries carry the producer's identifier (Requirement 3.4), and inside a consumer span
/// parented to the record's W3C <c>traceparent</c>, so the drain work appears in the originating
/// trace (Requirement 1.3). A missing or malformed traceparent yields an unparented span rather
/// than a failure.
/// </para>
///
/// <para>
/// <b>Unroutable messages.</b> A message whose <see cref="OutboxMessage.EventType"/> has no
/// matching handler (or more than one) is routed through
/// <see cref="IOutboxDrainer.ApplyFailureAsync"/> exactly like a handler exception. That keeps the
/// claim query from re-selecting it immediately — it backs off on the standard schedule and
/// eventually dead-letters with a clear reason — instead of spinning on every poll. A warning is
/// logged for each such message so a missing handler registration is visible in logs before the
/// row reaches the dead-letter store.
/// </para>
/// </summary>
public class OutboxDrainBackgroundService : BackgroundService
{
    /// <summary>Maximum number of messages claimed per pass.</summary>
    internal const int BatchSize = 100;

    /// <summary>Delay between drain passes.</summary>
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private const string WorkerName = nameof(OutboxDrainBackgroundService);

    /// <summary>Span name prefix for the per-message consumer span.</summary>
    internal const string ActivityName = "outbox.deliver";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OutboxDrainBackgroundService> _logger;
    private readonly PlatformMetrics? _metrics;

    public OutboxDrainBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<OutboxDrainBackgroundService> logger,
        PlatformMetrics? metrics = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _metrics = metrics;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Outbox drain background service starting");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var drainer = scope.ServiceProvider.GetRequiredService<IOutboxDrainer>();
                var handlers = scope.ServiceProvider.GetRequiredService<IEnumerable<IOutboxMessageHandler>>().ToList();

                await DrainOnceAsync(drainer, handlers, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Claiming itself failed (e.g. the database is unreachable). The pass is a failed
                // unit of work; pending rows remain in the table and are retried next pass.
                _logger.LogError(ex, "Outbox drain pass failed");
                _metrics?.RecordWorkerOutcome(WorkerName, success: false);
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("Outbox drain background service stopping");
    }

    /// <summary>
    /// Runs a single drain pass: claim a batch and dispatch each message in the claimed
    /// (aggregate, sequence) order. Each message is its own unit of work for the worker outcome
    /// metric (Requirement 2.3).
    /// </summary>
    internal async Task DrainOnceAsync(
        IOutboxDrainer drainer,
        IReadOnlyList<IOutboxMessageHandler> handlers,
        CancellationToken ct)
    {
        var batch = await drainer.ClaimPendingAsync(BatchSize, DateTime.UtcNow, ct);

        foreach (var message in batch)
        {
            ct.ThrowIfCancellationRequested();

            // Adopt the originating Correlation_Id for the whole unit of work so every log entry
            // written while handling this message — including inside the handler and any library
            // code it calls — carries the producer's identifier (Requirement 3.4).
            using var correlationScope = CorrelationContext.BeginScope(message.CorrelationId);

            // Join the drain span to the trace that enqueued the message (Requirement 1.3). Null
            // when no listener is registered, and unparented when the record carries no usable
            // traceparent — neither case affects delivery.
            using var activity = StartDrainActivity(message);

            try
            {
                var handler = ResolveHandler(handlers, message.EventType);
                await handler.HandleAsync(message, ct);
                await drainer.MarkDeliveredAsync(message.Id, DateTime.UtcNow, ct);
                activity?.SetStatus(ActivityStatusCode.Ok);
                _metrics?.RecordWorkerOutcome(WorkerName, success: true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Shutdown: leave the message pending so it is redelivered after restart.
                throw;
            }
            catch (Exception ex)
            {
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);

                if (ex is UnroutableOutboxMessageException)
                {
                    _logger.LogWarning(
                        "Outbox message {MessageId} of type {EventType} has no usable handler: {Reason}",
                        message.Id, message.EventType, ex.Message);
                }
                else
                {
                    _logger.LogError(ex,
                        "Outbox delivery failed for message {MessageId} of type {EventType}",
                        message.Id, message.EventType);
                }

                await ApplyFailureAsync(drainer, message, ex.Message, ct);
                _metrics?.RecordWorkerOutcome(WorkerName, success: false);
            }
        }
    }

    /// <summary>
    /// Starts the consumer span for one message, parented to the trace recorded on the record when
    /// its <see cref="OutboxMessage.TraceContext"/> is a usable W3C <c>traceparent</c>, otherwise
    /// unparented (Requirement 1.3). A null/blank/malformed traceparent is a degradation, never a
    /// delivery failure. Returns <c>null</c> when no tracing listener is registered.
    /// </summary>
    internal static Activity? StartDrainActivity(OutboxMessage message)
    {
        var name = $"{ActivityName} {message.EventType}";

        var activity = PlatformTracing.TryParseTraceParent(message.TraceContext, out var parent)
            ? PlatformTracing.Source.StartActivity(name, ActivityKind.Consumer, parent)
            : PlatformTracing.Source.StartActivity(name, ActivityKind.Consumer);

        if (activity is not null)
        {
            activity.SetTag("messaging.system", "outbox");
            activity.SetTag("messaging.operation", "process");
            activity.SetTag("messaging.message.id", message.Id);
            activity.SetTag("outbox.event_type", message.EventType);
            activity.SetTag("outbox.aggregate_id", message.AggregateId);
            activity.SetTag("outbox.retry_count", message.RetryCount);

            if (!string.IsNullOrWhiteSpace(message.CorrelationId))
            {
                activity.SetTag(CorrelationContext.LogPropertyName, message.CorrelationId);
            }
        }

        return activity;
    }

    private async Task ApplyFailureAsync(
        IOutboxDrainer drainer,
        OutboxMessage message,
        string error,
        CancellationToken ct)
    {
        try
        {
            var deadLettered = await drainer.ApplyFailureAsync(message.Id, error, DateTime.UtcNow, ct);
            if (deadLettered)
            {
                _logger.LogError(
                    "Outbox message {MessageId} of type {EventType} moved to dead-letter after exhausting retries",
                    message.Id, message.EventType);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failureEx)
        {
            // The row simply stays pending and is retried on a later pass.
            _logger.LogError(failureEx,
                "Failed to record delivery failure for outbox message {MessageId}", message.Id);
        }
    }

    private static IOutboxMessageHandler ResolveHandler(
        IReadOnlyList<IOutboxMessageHandler> handlers,
        string eventType)
    {
        var matches = handlers
            .Where(h => string.Equals(h.EventType, eventType, StringComparison.Ordinal))
            .ToList();

        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new UnroutableOutboxMessageException(
                $"No IOutboxMessageHandler is registered for event type '{eventType}'."),
            _ => throw new UnroutableOutboxMessageException(
                $"{matches.Count} IOutboxMessageHandler registrations claim event type '{eventType}'; dispatch is ambiguous."),
        };
    }
}

/// <summary>
/// Raised when a claimed outbox message cannot be routed to exactly one handler. Treated as a
/// delivery failure so the message backs off and eventually dead-letters rather than being
/// re-claimed on every poll.
/// </summary>
public sealed class UnroutableOutboxMessageException : Exception
{
    public UnroutableOutboxMessageException(string message) : base(message) { }
}
