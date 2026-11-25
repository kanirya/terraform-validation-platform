using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Platform-defined metric instruments published on the <see cref="ObservabilityRegistration.MeterName"/>
/// meter, which is already added to the OpenTelemetry metrics pipeline by
/// <see cref="ObservabilityRegistration.AddPlatformObservability"/>. Because the meter name is
/// registered there, every instrument created here is exported through the same (optional) OTLP
/// exporter and scraped from <c>/metrics</c> when metrics are enabled.
///
/// Instruments:
/// <list type="bullet">
///   <item><c>http.server.request.count</c> — request count per route (Requirement 2.2).</item>
///   <item><c>http.server.request.duration</c> — request latency in milliseconds per route (Requirement 2.2).</item>
///   <item><c>http.server.request.errors</c> — error count per route (Requirement 2.2).</item>
///   <item><c>worker.unit_of_work.count</c> — background-service units of work tagged with
///         <c>outcome</c> = <c>success</c> | <c>failure</c> (Requirement 2.3).</item>
///   <item><c>outbox.pending.count</c> — observable gauge of pending <c>outbox_messages</c> rows
///         (Requirement 2.4).</item>
///   <item><c>deadletter.count</c> — observable gauge of <c>dead_letter_messages</c> rows
///         (Requirement 8.4).</item>
/// </list>
///
/// Registered as a singleton so instrument state is process-wide. Recording is allocation-light and
/// never throws into the caller's path: when no exporter/listener is attached the SDK records to a
/// no-op sink, so metrics never fail a request or a unit of work (graceful degradation).
/// </summary>
public sealed class PlatformMetrics : IDisposable
{
    /// <summary>Instrument name for the per-route HTTP request counter.</summary>
    public const string HttpRequestCountName = "http.server.request.count";

    /// <summary>Instrument name for the per-route HTTP request latency histogram.</summary>
    public const string HttpRequestDurationName = "http.server.request.duration";

    /// <summary>Instrument name for the per-route HTTP error counter.</summary>
    public const string HttpRequestErrorsName = "http.server.request.errors";

    /// <summary>Instrument name for the background-service unit-of-work outcome counter.</summary>
    public const string WorkerOutcomeName = "worker.unit_of_work.count";

    /// <summary>Instrument name for the outbox pending queue-depth gauge (Requirement 2.4).</summary>
    public const string OutboxPendingCountName = "outbox.pending.count";

    /// <summary>Instrument name for the dead-letter queue-depth gauge (Requirement 8.4).</summary>
    public const string DeadLetterCountName = "deadletter.count";

    /// <summary>Tag value recorded for a successfully completed unit of work.</summary>
    public const string OutcomeSuccess = "success";

    /// <summary>Tag value recorded for a failed unit of work.</summary>
    public const string OutcomeFailure = "failure";

    /// <summary>Route tag value used when no endpoint/route template could be resolved.</summary>
    private const string UnknownRoute = "unknown";

    private readonly Meter _meter;
    private readonly Counter<long> _httpRequestCount;
    private readonly Histogram<double> _httpRequestDuration;
    private readonly Counter<long> _httpRequestErrors;
    private readonly Counter<long> _workerOutcome;
    private readonly ObservableGauge<long> _outboxPendingCount;
    private readonly ObservableGauge<long> _deadLetterCount;
    private readonly IServiceScopeFactory? _scopeFactory;

    /// <summary>
    /// Creates the platform instruments.
    /// </summary>
    /// <param name="scopeFactory">
    /// Used by the queue-depth gauge callbacks to resolve a scoped <see cref="PlatformDbContext"/>
    /// (this type is a singleton, the context is scoped). When null — e.g. in tests that only
    /// exercise the counters — the gauges are still published but report no measurement.
    /// </param>
    public PlatformMetrics(IServiceScopeFactory? scopeFactory = null)
    {
        _scopeFactory = scopeFactory;
        _meter = new Meter(ObservabilityRegistration.MeterName);

        _httpRequestCount = _meter.CreateCounter<long>(
            HttpRequestCountName,
            unit: "{request}",
            description: "Number of HTTP server requests handled, tagged by route.");

        _httpRequestDuration = _meter.CreateHistogram<double>(
            HttpRequestDurationName,
            unit: "ms",
            description: "Duration of HTTP server requests in milliseconds, tagged by route.");

        _httpRequestErrors = _meter.CreateCounter<long>(
            HttpRequestErrorsName,
            unit: "{request}",
            description: "Number of HTTP server requests that failed, tagged by route.");

        _workerOutcome = _meter.CreateCounter<long>(
            WorkerOutcomeName,
            unit: "{unit_of_work}",
            description: "Background-service units of work completed, tagged by worker and outcome.");

        _outboxPendingCount = _meter.CreateObservableGauge(
            OutboxPendingCountName,
            ObserveOutboxPendingCount,
            unit: "{message}",
            description: "Current number of outbox messages awaiting delivery (queue depth).");

        _deadLetterCount = _meter.CreateObservableGauge(
            DeadLetterCountName,
            ObserveDeadLetterCount,
            unit: "{message}",
            description: "Current number of messages in the dead-letter store.");
    }

    /// <summary>
    /// Records one completed HTTP request: increments the request counter, records its latency, and
    /// increments the error counter when the request failed. A request is considered failed when it
    /// terminated in an unhandled exception or produced a 5xx status code (Requirement 2.2).
    /// </summary>
    /// <param name="route">Route template (e.g. <c>api/v1/workspaces/{id}</c>). Falls back to
    /// <c>unknown</c> when routing produced no template, keeping tag cardinality bounded.</param>
    /// <param name="method">HTTP method of the request.</param>
    /// <param name="statusCode">Response status code.</param>
    /// <param name="durationMs">Elapsed wall-clock time for the request, in milliseconds.</param>
    /// <param name="unhandledException">True when the request terminated in an unhandled exception.</param>
    public void RecordHttpRequest(
        string? route,
        string? method,
        int statusCode,
        double durationMs,
        bool unhandledException = false)
    {
        var routeTag = string.IsNullOrWhiteSpace(route) ? UnknownRoute : route;
        var methodTag = string.IsNullOrWhiteSpace(method) ? UnknownRoute : method;

        var tags = new TagList
        {
            { "route", routeTag },
            { "method", methodTag },
            { "status_code", statusCode }
        };

        _httpRequestCount.Add(1, tags);
        _httpRequestDuration.Record(durationMs, tags);

        if (unhandledException || statusCode >= 500)
        {
            _httpRequestErrors.Add(1, tags);
        }
    }

    /// <summary>
    /// Records the outcome of a single background-service unit of work as success or failure
    /// (Requirement 2.3).
    /// </summary>
    /// <param name="worker">Logical worker name (typically the background service type name).</param>
    /// <param name="success">True when the unit of work completed successfully.</param>
    public void RecordWorkerOutcome(string worker, bool success)
    {
        _workerOutcome.Add(1, new TagList
        {
            { "worker", string.IsNullOrWhiteSpace(worker) ? UnknownRoute : worker },
            { "outcome", success ? OutcomeSuccess : OutcomeFailure }
        });
    }

    /// <summary>
    /// The meter carrying this instance's instruments. Exposed to tests so a
    /// <see cref="MeterListener"/> can be scoped to a single instance (multiple instances share the
    /// meter <em>name</em>).
    /// </summary>
    internal Meter Meter => _meter;

    /// <summary>
    /// Observes the outbox queue depth: the number of <c>outbox_messages</c> rows still in the
    /// <see cref="OutboxMessage.StatusPending"/> state (Requirement 2.4).
    /// </summary>
    private IEnumerable<Measurement<long>> ObserveOutboxPendingCount() =>
        ObserveTableCount(db => db.OutboxMessages
            .AsNoTracking()
            .LongCount(m => m.Status == OutboxMessage.StatusPending));

    /// <summary>
    /// Observes the dead-letter queue depth: the number of <c>dead_letter_messages</c> rows
    /// (Requirement 8.4).
    /// </summary>
    private IEnumerable<Measurement<long>> ObserveDeadLetterCount() =>
        ObserveTableCount(db => db.DeadLetterMessages.AsNoTracking().LongCount());

    /// <summary>
    /// Runs a count query in its own scope and reports it as a single measurement.
    ///
    /// Observable-gauge callbacks are invoked synchronously by the SDK on collection, so the count
    /// is executed synchronously against a short-lived scoped <see cref="PlatformDbContext"/>.
    /// Any failure (database unreachable, scope/root provider disposed during shutdown, migration
    /// not yet applied) yields no measurement instead of propagating: a metrics callback must never
    /// throw into the SDK's collection loop (graceful degradation).
    /// </summary>
    private IEnumerable<Measurement<long>> ObserveTableCount(Func<PlatformDbContext, long> count)
    {
        if (_scopeFactory is null)
        {
            return Array.Empty<Measurement<long>>();
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            return new[] { new Measurement<long>(count(db)) };
        }
        catch
        {
            // Never fail metric collection because of a transient database or lifetime error.
            return Array.Empty<Measurement<long>>();
        }
    }

    public void Dispose() => _meter.Dispose();
}
