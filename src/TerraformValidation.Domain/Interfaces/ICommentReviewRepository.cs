using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Interfaces;

/// <summary>
/// Persistence gateway for the design collaboration aggregate: anchored comment threads
/// (<see cref="DesignComment"/>), their chronological <see cref="CommentReply"/> children, and the
/// per-design <see cref="ReviewState"/>. It also exposes the collaborator-role lookup needed to gate
/// comment creation on at-least-commenter access (Requirements 13.1, 13.2, 13.4–13.9, 23.2). Reads
/// and writes are org-scoped by the ambient RLS session.
/// </summary>
public interface ICommentReviewRepository
{
    // ---- Comments (AC 13.1, 13.4, 13.5) ----

    /// <summary>Returns a comment thread with its replies loaded, or <c>null</c> when absent.</summary>
    Task<DesignComment?> GetCommentAsync(Guid commentId, CancellationToken ct = default);

    /// <summary>
    /// Returns every comment thread for a design with replies loaded. When
    /// <paramref name="includeResolved"/> is <c>false</c>, resolved threads are omitted so their
    /// markers stay hidden from the default canvas view (AC 13.4).
    /// </summary>
    Task<List<DesignComment>> GetCommentsByDesignAsync(Guid designId, bool includeResolved, CancellationToken ct = default);

    Task<DesignComment> AddCommentAsync(DesignComment comment, CancellationToken ct = default);
    Task UpdateCommentAsync(DesignComment comment, CancellationToken ct = default);

    // ---- Replies (AC 13.2) ----

    /// <summary>Appends a reply and returns the stored entity.</summary>
    Task<CommentReply> AddReplyAsync(CommentReply reply, CancellationToken ct = default);

    /// <summary>Returns a thread's replies in chronological (oldest-first) order (AC 13.2).</summary>
    Task<List<CommentReply>> GetRepliesAsync(Guid commentId, CancellationToken ct = default);

    // ---- Review state (AC 13.6–13.8) ----

    /// <summary>Returns the single review state for a design, or <c>null</c> when never submitted.</summary>
    Task<ReviewState?> GetReviewStateAsync(Guid designId, CancellationToken ct = default);

    Task<ReviewState> AddReviewStateAsync(ReviewState state, CancellationToken ct = default);
    Task UpdateReviewStateAsync(ReviewState state, CancellationToken ct = default);

    // ---- Access gating (AC 13.9) ----

    /// <summary>
    /// Returns the role a user holds on a design via an explicit <see cref="DesignCollaborator"/>
    /// grant, or <c>null</c> when the user has no grant.
    /// </summary>
    Task<DesignRole?> GetCollaboratorRoleAsync(Guid designId, Guid userId, CancellationToken ct = default);
}
