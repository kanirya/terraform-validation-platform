using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Orchestrates the Design comment and review flow (Requirement 13): creating anchored comment
/// threads, appending chronological replies, resolving and reopening threads, and driving the
/// submit-for-review → approve / request-changes state machine. Comment and reply creation is gated
/// on at-least-commenter access to the Design (AC 13.9).
/// </summary>
public interface ICommentReviewService
{
    // ---- Comments (AC 13.1, 13.9) ----

    /// <summary>
    /// Creates a comment thread anchored to a specific Node and returns it with an empty reply list.
    /// Requires the author to hold at least commenter access (AC 13.1, 13.9).
    /// </summary>
    Task<DesignComment> CreateNodeCommentAsync(Guid designId, Guid anchorNodeId, Guid authorId, string body, CancellationToken ct = default);

    /// <summary>
    /// Creates a comment thread anchored to a Canvas region coordinate. Requires the author to hold
    /// at least commenter access (AC 13.1, 13.9).
    /// </summary>
    Task<DesignComment> CreateRegionCommentAsync(Guid designId, double anchorX, double anchorY, Guid authorId, string body, CancellationToken ct = default);

    // ---- Replies (AC 13.2, 13.9) ----

    /// <summary>
    /// Appends a reply to a thread in chronological order. Requires the author to hold at least
    /// commenter access (AC 13.2, 13.9).
    /// </summary>
    Task<CommentReply> ReplyAsync(Guid commentId, Guid authorId, string body, CancellationToken ct = default);

    // ---- Resolve / reopen (AC 13.4, 13.5) ----

    /// <summary>Marks a thread resolved so its marker is hidden from the default view (AC 13.4).</summary>
    Task<DesignComment> ResolveAsync(Guid commentId, CancellationToken ct = default);

    /// <summary>Reopens a resolved thread, restoring its unresolved state and marker (AC 13.5).</summary>
    Task<DesignComment> ReopenAsync(Guid commentId, CancellationToken ct = default);

    /// <summary>Returns a single comment thread with its chronological replies, or <c>null</c>.</summary>
    Task<DesignComment?> GetCommentAsync(Guid commentId, CancellationToken ct = default);

    /// <summary>
    /// Returns a design's comment threads. Resolved threads are excluded unless
    /// <paramref name="includeResolved"/> is <c>true</c> (AC 13.4).
    /// </summary>
    Task<IReadOnlyList<DesignComment>> GetCommentsAsync(Guid designId, bool includeResolved = false, CancellationToken ct = default);

    // ---- Review flow (AC 13.6–13.8) ----

    /// <summary>
    /// Submits a Design for review, setting its review state to in-review and recording the
    /// requested reviewers (AC 13.6).
    /// </summary>
    Task<ReviewState> SubmitForReviewAsync(Guid designId, IReadOnlyList<Guid> requestedReviewers, CancellationToken ct = default);

    /// <summary>
    /// Records a reviewer's approval; when every requested reviewer has approved the Design becomes
    /// approved (AC 13.7).
    /// </summary>
    Task<ReviewState> ApproveAsync(Guid designId, Guid reviewerId, CancellationToken ct = default);

    /// <summary>
    /// Records a reviewer's change request, moving the Design to changes-requested and recording the
    /// requesting reviewer (AC 13.8).
    /// </summary>
    Task<ReviewState> RequestChangesAsync(Guid designId, Guid reviewerId, CancellationToken ct = default);

    /// <summary>Returns the current review state for a design, or <c>null</c> when never submitted.</summary>
    Task<ReviewState?> GetReviewStateAsync(Guid designId, CancellationToken ct = default);
}
