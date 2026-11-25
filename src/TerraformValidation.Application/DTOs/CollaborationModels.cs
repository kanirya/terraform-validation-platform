using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.DTOs;

/// <summary>
/// The mutable slice of a participant's presence that a client pushes as it moves and selects
/// (Requirements 12.2, 12.3, 12.6). Identity, color, and display name are assigned on join and are
/// not carried here.
/// </summary>
public sealed record PresenceState(
    double CursorX,
    double CursorY,
    IReadOnlyList<Guid> Selection,
    Guid? FollowTarget);

/// <summary>
/// The result of joining a Design's realtime collaboration session: the joiner's assigned color and
/// a snapshot of everyone currently present (Requirements 24.1, 24.2).
/// </summary>
public sealed record CollabSession(
    Guid DesignId,
    Guid UserId,
    string Color,
    IReadOnlyList<PresenceRecord> Participants);

/// <summary>The kind of message carried on a Design's realtime channel.</summary>
public enum CollabFrameKind
{
    /// <summary>An opaque CRDT update to be merged by every participant (Requirements 12.4, 12.5, 24.4).</summary>
    Op,

    /// <summary>A participant's presence changed (cursor/selection/follow) (Requirements 12.2, 12.3).</summary>
    Presence,

    /// <summary>A participant left the session; remove their presence indicators (Requirements 12.9, 24.3).</summary>
    Leave,
}

/// <summary>
/// A single message relayed over a Design's realtime channel via Redis pub/sub. The
/// <see cref="SenderUserId"/> lets a subscriber suppress echoing a participant's own frames back to
/// them. <see cref="Payload"/> is the raw CRDT update bytes for <see cref="CollabFrameKind.Op"/> and
/// a UTF-8 JSON <see cref="PresenceRecord"/> for <see cref="CollabFrameKind.Presence"/>; it is empty
/// for <see cref="CollabFrameKind.Leave"/>.
/// </summary>
public sealed record CollabFrame(CollabFrameKind Kind, Guid SenderUserId, byte[] Payload);
