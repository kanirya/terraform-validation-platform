namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// The Studio lifecycle events for which telemetry is emitted (Requirement 25.4): design open,
/// save, generation, export, and collaboration-session events.
/// </summary>
public enum StudioTelemetryEventType
{
    DesignOpened,
    DesignSaved,
    Generation,
    Export,
    Collaboration,
}

/// <summary>
/// A single telemetry event. <see cref="Attributes"/> carries additional, non-metric context
/// (counts, durations, target names). Any secret or credential property values MUST already be
/// scrubbed before the event reaches <see cref="IStudioTelemetry.Track"/>; the implementation
/// scrubs again as a safety net so no secret value is ever recorded (Requirement 25.4,
/// Property 47).
/// </summary>
public sealed record StudioTelemetryEvent
{
    public required StudioTelemetryEventType EventType { get; init; }
    public Guid? OrganizationId { get; init; }
    public Guid? DesignId { get; init; }
    public Guid? ActorId { get; init; }
    public IReadOnlyDictionary<string, object?>? Attributes { get; init; }
}

/// <summary>
/// Emits Studio product telemetry for design open/save/generation/export/collaboration events
/// (Requirement 25.4). Implementations MUST NOT record resource configuration secret values; event
/// payloads are scrubbed through <see cref="TerraformValidation.Application.Services.StudioSecretScrubber"/>
/// before emission. Emission is best-effort and never throws into the caller's path.
/// </summary>
public interface IStudioTelemetry
{
    /// <summary>Records an arbitrary Studio telemetry event, scrubbing its payload first.</summary>
    void Track(StudioTelemetryEvent evt);

    /// <summary>Records that a design was opened (Requirement 25.4).</summary>
    void TrackDesignOpened(Guid organizationId, Guid designId, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null);

    /// <summary>Records that a design was saved (Requirement 25.4).</summary>
    void TrackDesignSaved(Guid organizationId, Guid designId, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null);

    /// <summary>Records a Terraform generation event for a design (Requirement 25.4).</summary>
    void TrackGeneration(Guid organizationId, Guid designId, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null);

    /// <summary>Records an export event for a design, tagged by <paramref name="target"/>
    /// (workspace/vcs/archive/image/...) (Requirement 25.4).</summary>
    void TrackExport(Guid organizationId, Guid designId, string target, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null);

    /// <summary>Records a collaboration-session event (join/leave/present) for a design
    /// (Requirement 25.4).</summary>
    void TrackCollaboration(Guid organizationId, Guid designId, string sessionEvent, Guid? actorId = null,
        IReadOnlyDictionary<string, object?>? attributes = null);
}
