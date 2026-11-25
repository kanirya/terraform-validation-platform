namespace TerraformValidation.Domain.ValueObjects;

/// <summary>
/// Ephemeral presence for a single participant in a Design's realtime collaboration session
/// (Requirements 12.2, 12.3, 12.9, 24.2, 24.3). A record of this shape lives in the shared Redis
/// presence store keyed by Design; a per-member TTL heartbeat keeps it alive and its expiry (or an
/// explicit leave) removes the participant's cursor, selection, and indicators within 5 seconds.
///
/// <para>
/// This is a pure value object (no I/O) so it can be serialized to/from the presence store and
/// broadcast over the realtime channel unchanged.
/// </para>
/// </summary>
public sealed record PresenceRecord
{
    /// <summary>The participant this presence belongs to.</summary>
    public Guid UserId { get; init; }

    /// <summary>The participant's current pointer X position on the Canvas (world coordinates). (AC 12.2)</summary>
    public double CursorX { get; init; }

    /// <summary>The participant's current pointer Y position on the Canvas (world coordinates). (AC 12.2)</summary>
    public double CursorY { get; init; }

    /// <summary>The node ids the participant currently has selected. (AC 12.3)</summary>
    public IReadOnlyList<Guid> Selection { get; init; } = Array.Empty<Guid>();

    /// <summary>The participant currently being followed in Follow Mode, when any. (AC 12.6)</summary>
    public Guid? FollowTarget { get; init; }

    /// <summary>A stable display color associated with the participant. (AC 12.3)</summary>
    public string Color { get; init; } = "#888888";

    /// <summary>An optional human-readable label shown next to the participant's cursor. (AC 12.2)</summary>
    public string? DisplayName { get; init; }

    /// <summary>The Unix-epoch milliseconds timestamp of the last presence update (heartbeat freshness).</summary>
    public long TimestampUnixMs { get; init; }
}
