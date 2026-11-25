using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Serilog enricher that attaches the distributed-tracing <c>Trace_Id</c> from
/// <see cref="Activity.Current"/> to every log event (Requirement 3.3).
///
/// Works for both request spans (created by the ASP.NET Core instrumentation) and worker spans
/// (created from <see cref="ObservabilityRegistration.ActivitySourceName"/>), so log entries join to
/// traces regardless of where they were emitted.
///
/// When no ambient activity exists — or the activity uses the legacy hierarchical id format and has
/// no W3C trace id — the property is omitted rather than emitted as an all-zero placeholder, keeping
/// the field absent when no trace exists.
/// </summary>
public sealed class TraceIdEnricher : ILogEventEnricher
{
    /// <summary>Structured-log property name carrying the trace identifier.</summary>
    public const string LogPropertyName = "Trace_Id";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        var traceId = ResolveTraceId();
        if (traceId is null)
        {
            return;
        }

        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(LogPropertyName, traceId));
    }

    /// <summary>
    /// Returns the current W3C trace id, or <c>null</c> when there is no ambient activity carrying
    /// one.
    /// </summary>
    internal static string? ResolveTraceId()
    {
        var activity = Activity.Current;
        if (activity is null)
        {
            return null;
        }

        var traceId = activity.TraceId;
        if (traceId == default)
        {
            return null;
        }

        return traceId.ToHexString();
    }
}
