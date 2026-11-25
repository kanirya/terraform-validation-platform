using System.Diagnostics;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Shared <see cref="ActivitySource"/> for platform-authored spans plus the W3C
/// <c>traceparent</c> helpers used to carry a trace across an asynchronous boundary such as the
/// transactional outbox (Requirement 1.3).
///
/// <para>
/// The source name matches <see cref="ObservabilityRegistration.ActivitySourceName"/>, which the
/// tracer provider subscribes to unconditionally, so spans started here participate in the same
/// pipeline as request and Npgsql spans. When no listener is registered (unit tests, or a host that
/// never called <c>AddPlatformObservability</c>) <see cref="ActivitySource.StartActivity"/> simply
/// returns <c>null</c> and callers proceed untraced — tracing never changes behaviour.
/// </para>
///
/// <para>
/// The static initializer pins <see cref="Activity.DefaultIdFormat"/> to
/// <see cref="ActivityIdFormat.W3C"/> and forces it, so <see cref="Activity.Id"/> is always a
/// well-formed <c>traceparent</c> (<c>00-{trace-id}-{span-id}-{flags}</c>). That is what makes
/// <see cref="CurrentTraceParent"/> safe to persist and <see cref="TryParseTraceParent"/> able to
/// rehydrate it on the consuming side.
/// </para>
/// </summary>
public static class PlatformTracing
{
    static PlatformTracing()
    {
        // OpenTelemetry sets these too; doing it here means workers and tests that never build a
        // tracer provider still produce/consume W3C ids rather than hierarchical ones.
        Activity.DefaultIdFormat = ActivityIdFormat.W3C;
        Activity.ForceDefaultIdFormat = true;
    }

    /// <summary>ActivitySource used for platform-authored spans (Requirement 1.2).</summary>
    public static readonly ActivitySource Source = new(ObservabilityRegistration.ActivitySourceName);

    /// <summary>
    /// The W3C <c>traceparent</c> of the ambient activity, or <c>null</c> when there is no ambient
    /// activity (or it somehow carries a non-W3C id, in which case there is no traceparent to
    /// propagate and callers must not persist a malformed value).
    /// </summary>
    public static string? CurrentTraceParent()
    {
        var activity = Activity.Current;
        if (activity is null || activity.IdFormat != ActivityIdFormat.W3C)
        {
            return null;
        }

        return activity.Id;
    }

    /// <summary>
    /// Parses a persisted W3C <c>traceparent</c> into an <see cref="ActivityContext"/> that can be
    /// used as the parent of a consumer span. Returns <c>false</c> for a null, blank or malformed
    /// value so the caller can start an unparented span instead of failing the unit of work.
    /// </summary>
    public static bool TryParseTraceParent(string? traceParent, out ActivityContext context)
    {
        if (string.IsNullOrWhiteSpace(traceParent))
        {
            context = default;
            return false;
        }

        // isRemote: the parent span was produced by a different logical execution (the enqueueing
        // request), which is exactly the semantics of an outbox hand-off.
        return ActivityContext.TryParse(traceParent.Trim(), traceState: null, isRemote: true, out context);
    }
}
