using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Security;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Server-side realtime collaboration for Designs (Requirements 12, 24). Backs the per-Design
/// <c>CollabBridge</c> WebSocket, which mirrors the existing terminal/LSP bridge pattern:
/// authenticate the socket, authorize at least commenter access within the same organization, then
/// relay CRDT ops and presence to every participant via Redis pub/sub.
///
/// <para>
/// Presence is ephemeral and lives in a shared Redis store keyed by Design. Each participant's
/// record carries a per-member TTL that a heartbeat refreshes; an explicit leave removes it
/// immediately and a lapsed heartbeat expires it within 5 seconds, so cursors, selections, and
/// indicators disappear promptly on leave or disconnect (AC 12.9, 24.3).
/// </para>
/// </summary>
public interface ICollaborationService
{
    /// <summary>
    /// Evaluates whether <paramref name="userId"/> in <paramref name="requesterOrgId"/> may
    /// participate in the Design's session. Access requires the Design to be visible to the caller's
    /// organization and the caller to hold at least commenter access; a cross-organization request
    /// is reported as <see cref="AccessDecision.NotFound"/> so existence is never disclosed across
    /// the tenant boundary (AC 12.10, 24.6, 21.1, 21.2). This runs before the socket is upgraded.
    /// </summary>
    Task<AccessDecision> AuthorizeAsync(Guid designId, Guid userId, Guid requesterOrgId, CancellationToken ct = default);

    /// <summary>
    /// Authorizes (see <see cref="AuthorizeAsync"/>), records the participant's initial presence in
    /// the shared store, and returns the participant's assigned color plus a snapshot of everyone
    /// currently present (AC 24.1, 24.2). Throws when access is denied.
    /// </summary>
    Task<CollabSession> JoinAsync(Guid designId, Guid userId, Guid requesterOrgId, string? displayName, CancellationToken ct = default);

    /// <summary>
    /// Refreshes the participant's presence TTL so it does not expire while they remain connected.
    /// Clients call this on a cadence shorter than the TTL (AC 24.2, 24.3).
    /// </summary>
    Task HeartbeatAsync(Guid designId, Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Updates the participant's mutable presence (cursor, selection, follow target), refreshes the
    /// TTL, and broadcasts the change to other participants (AC 12.2, 12.3, 12.6).
    /// </summary>
    Task UpdatePresenceAsync(Guid designId, Guid userId, PresenceState state, CancellationToken ct = default);

    /// <summary>
    /// Removes the participant's presence from the shared store immediately and broadcasts a leave
    /// so remaining participants drop their indicators (AC 12.9, 24.3).
    /// </summary>
    Task LeaveAsync(Guid designId, Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Publishes a CRDT update to the Design's channel so every participant converges to the same
    /// state (AC 12.4, 12.5, 24.4). The <paramref name="senderUserId"/> lets subscribers avoid
    /// echoing an op back to its origin.
    /// </summary>
    Task BroadcastOpAsync(Guid designId, Guid senderUserId, ReadOnlyMemory<byte> crdtUpdate, CancellationToken ct = default);

    /// <summary>
    /// Subscribes to the Design's realtime channel, yielding every CRDT op, presence update, and
    /// leave frame until the token is cancelled. Consumers filter out frames whose
    /// <see cref="CollabFrame.SenderUserId"/> is their own participant.
    /// </summary>
    IAsyncEnumerable<CollabFrame> SubscribeAsync(Guid designId, CancellationToken ct = default);

    /// <summary>
    /// Returns everyone currently present in the Design's session. Members whose TTL has lapsed are
    /// excluded (and lazily pruned), so the result reflects presence within the 5-second expiry
    /// window (AC 12.9, 24.3).
    /// </summary>
    Task<IReadOnlyList<PresenceRecord>> GetPresenceAsync(Guid designId, CancellationToken ct = default);
}
