using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Services;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Emits Studio product telemetry (Requirement 25.4) for design open/save/generation/export and
/// collaboration-session events. Events are published two ways:
/// <list type="bullet">
///   <item>a <c>studio.events.count</c> counter on the platform meter, tagged only by low-cardinality
///         dimensions (event type, export target, collaboration event) so it is exported through the
///         same optional OTLP/Prometheus pipeline as the rest of the platform's metrics; and</item>
///   <item>a structured information log carrying the event's context (organization, design, actor,
///         and scrubbed attributes) for richer product analytics.</item>
/// </list>
///
/// <para>
/// <b>Secret safety (Requirement 25.4, Property 47).</b> Design-derived attributes may reference
/// resource configuration; before any value is recorded or logged it is passed through
/// <see cref="StudioSecretScrubber"/>, which replaces secret/credential values with a redaction marker.
/// Identifiers and scrubbed attributes are the only design-derived data that leaves the process, so
/// no secret value is ever recorded. Attribute values are never used as metric tags, keeping metric
/// cardinality bounded regardless of payload.
/// </para>
///
/// <para>
/// Emission is best-effort and never throws into the caller's path: a telemetry failure must not
/// fail the user action that produced the event (graceful degradation).
/// </para>
///
/// Registered as a singleton so instrument state is process-wide.
/// </summary>
public sealed class StudioTelemetry : IStudioTelemetry, IDisposable
{
    /// <summary>Instrument name for the Studio lifecycle-event counter.</summary>
    public const string EventCountName = "studio.events.count";

    private readonly Meter _meter;
    private readonly Counter<long> _eventCount;
    private readonly ILogger<StudioTelemetry> _logger;

    public StudioTelemetry(ILogger<StudioTelemetry> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _meter = new Meter(ObservabilityRegistration.MeterName);
        _eventCount = _meter.CreateCounter<long>(
            EventCountName,
            unit: "{event}",
            description: "Number of Studio lifecycle events (open/save/generate/export/collab), tagged by event type.");
    }

    public void Track(StudioTelemetryEvent evt)
    {
        if (evt is null)
        {
            return;
        }

        try
        {
            // Requirement 25.4 / Property 47: never emit secret values.
            var scrubbed = StudioSecretScrubber.Scrub(evt.Attributes);

            _eventCount.Add(1, new TagList
            {
                { "event_type", evt.EventType.ToString() },
            });

            _logger.LogInformation(
                "Studio telemetry {EventType} org={OrganizationId} design={DesignId} actor={ActorId} attributes={@Attributes}",
                evt.EventType, evt.OrganizationId, evt.DesignId, evt.ActorId, scrubbed);
        }
        catch (Exception ex)
        {
            // Telemetry must never fail the user action that produced the event.
            _logger.LogWarning(ex, "Failed to emit Studio telemetry event {EventType}", evt.EventType);
        }
    }

    public void TrackDesignOpened(Guid organizationId, Guid designId, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null)
        => Track(BuildEvent(StudioTelemetryEventType.DesignOpened, organizationId, designId, actorId, attributes));

    public void TrackDesignSaved(Guid organizationId, Guid designId, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null)
        => Track(BuildEvent(StudioTelemetryEventType.DesignSaved, organizationId, designId, actorId, attributes));

    public void TrackGeneration(Guid organizationId, Guid designId, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null)
        => Track(BuildEvent(StudioTelemetryEventType.Generation, organizationId, designId, actorId, attributes));

    public void TrackExport(Guid organizationId, Guid designId, string target, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null)
        => Track(BuildEvent(StudioTelemetryEventType.Export, organizationId, designId, actorId,
            WithAttribute(attributes, "target", target)));

    public void TrackCollaboration(Guid organizationId, Guid designId, string sessionEvent, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null)
        => Track(BuildEvent(StudioTelemetryEventType.Collaboration, organizationId, designId, actorId,
            WithAttribute(attributes, "session_event", sessionEvent)));

    public void Dispose() => _meter.Dispose();

    private static StudioTelemetryEvent BuildEvent(
        StudioTelemetryEventType type,
        Guid organizationId,
        Guid designId,
        Guid? actorId,
        IReadOnlyDictionary<string, object?>? attributes)
        => new()
        {
            EventType = type,
            OrganizationId = organizationId == Guid.Empty ? null : organizationId,
            DesignId = designId == Guid.Empty ? null : designId,
            ActorId = actorId,
            Attributes = attributes,
        };

    /// <summary>
    /// Returns a copy of <paramref name="attributes"/> with a single non-secret dimension added.
    /// Used to attach the export target / collaboration event kind without mutating the caller's map.
    /// </summary>
    private static IReadOnlyDictionary<string, object?> WithAttribute(
        IReadOnlyDictionary<string, object?>? attributes,
        string key,
        string value)
    {
        var merged = attributes is null
            ? new Dictionary<string, object?>(1)
            : new Dictionary<string, object?>(attributes);
        merged[key] = value;
        return merged;
    }
}
