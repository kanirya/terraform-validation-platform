using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository over the comment/review tables (<c>design_comments</c>,
/// <c>comment_replies</c>, <c>review_states</c>) and the <c>design_collaborators</c> role lookup.
/// Shares the scoped <see cref="PlatformDbContext"/> so writes participate in the ambient
/// org-scoped unit of work (Requirements 13.1–13.9, 23.2).
/// </summary>
public sealed class CommentReviewRepository : ICommentReviewRepository
{
    private readonly PlatformDbContext _db;

    public CommentReviewRepository(PlatformDbContext db)
        => _db = db ?? throw new ArgumentNullException(nameof(db));

    // ---- Comments ----

    public Task<DesignComment?> GetCommentAsync(Guid commentId, CancellationToken ct = default)
        => _db.DesignComments
            .Include(c => c.Replies.OrderBy(r => r.CreatedAt))
            .FirstOrDefaultAsync(c => c.Id == commentId, ct);

    public async Task<List<DesignComment>> GetCommentsByDesignAsync(Guid designId, bool includeResolved, CancellationToken ct = default)
    {
        var query = _db.DesignComments
            .Include(c => c.Replies.OrderBy(r => r.CreatedAt))
            .Where(c => c.DesignId == designId);

        if (!includeResolved)
            query = query.Where(c => !c.Resolved);

        return await query
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<DesignComment> AddCommentAsync(DesignComment comment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(comment);
        _db.DesignComments.Add(comment);
        await _db.SaveChangesAsync(ct);
        return comment;
    }

    public async Task UpdateCommentAsync(DesignComment comment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(comment);
        _db.DesignComments.Update(comment);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Replies ----

    public async Task<CommentReply> AddReplyAsync(CommentReply reply, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reply);
        _db.CommentReplies.Add(reply);
        await _db.SaveChangesAsync(ct);
        return reply;
    }

    public Task<List<CommentReply>> GetRepliesAsync(Guid commentId, CancellationToken ct = default)
        => _db.CommentReplies
            .Where(r => r.CommentId == commentId)
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(ct);

    // ---- Review state ----

    public Task<ReviewState?> GetReviewStateAsync(Guid designId, CancellationToken ct = default)
        => _db.ReviewStates.FirstOrDefaultAsync(r => r.DesignId == designId, ct);

    public async Task<ReviewState> AddReviewStateAsync(ReviewState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        _db.ReviewStates.Add(state);
        await _db.SaveChangesAsync(ct);
        return state;
    }

    public async Task UpdateReviewStateAsync(ReviewState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        _db.ReviewStates.Update(state);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Access gating ----

    public async Task<DesignRole?> GetCollaboratorRoleAsync(Guid designId, Guid userId, CancellationToken ct = default)
    {
        var collaborator = await _db.DesignCollaborators
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.DesignId == designId && c.UserId == userId, ct);

        return collaborator?.Role;
    }
}
