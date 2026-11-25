using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Services;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Implements the Design comment and review flow (Requirement 13).
///
/// <para>
/// Comment threads are anchored either to a Node (<see cref="DesignComment.AnchorNodeId"/>) or to a
/// Canvas region (<see cref="DesignComment.AnchorX"/>/<see cref="DesignComment.AnchorY"/>); replies
/// are appended chronologically (AC 13.1, 13.2). Resolving hides a thread's marker while retaining
/// it, and reopening restores it (AC 13.4, 13.5). The review lifecycle is delegated to the pure
/// <see cref="ReviewStateMachine"/> so the derived status is a deterministic function of the
/// accumulated approvals and change requests (AC 13.6–13.8). Comment and reply creation is gated on
/// at-least-commenter access to the Design (AC 13.9): the Design owner is treated as an implicit
/// admin, and every other user must hold a <see cref="DesignCollaborator"/> grant of at least
/// <see cref="DesignRole.Commenter"/>.
/// </para>
/// </summary>
public sealed class CommentReviewService : ICommentReviewService
{
    private readonly ICommentReviewRepository _repository;
    private readonly IInfraDesignRepository _designRepository;
    private readonly IAuditLogger _auditLogger;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CommentReviewService> _logger;

    public CommentReviewService(
        ICommentReviewRepository repository,
        IInfraDesignRepository designRepository,
        IAuditLogger auditLogger,
        ILogger<CommentReviewService> logger,
        TimeProvider? timeProvider = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _designRepository = designRepository ?? throw new ArgumentNullException(nameof(designRepository));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // ---------------------------------------------------------------- Comments (AC 13.1, 13.9)

    public async Task<DesignComment> CreateNodeCommentAsync(
        Guid designId, Guid anchorNodeId, Guid authorId, string body, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);

        var design = await RequireDesignAsync(designId, ct);
        await RequireCommenterAccessAsync(design, authorId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var comment = new DesignComment
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            DesignId = designId,
            AnchorNodeId = anchorNodeId,
            AnchorX = null,
            AnchorY = null,
            AuthorId = authorId,
            Body = body.Trim(),
            Resolved = false,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var saved = await _repository.AddCommentAsync(comment, ct);

        await SafeAuditAsync(design.OrganizationId, authorId, "Studio.Comment.Created",
            $"Created comment {saved.Id} anchored to node {anchorNodeId} on design {designId}", ct);

        _logger.LogInformation("Created node comment {CommentId} on design {DesignId}", saved.Id, designId);
        return saved;
    }

    public async Task<DesignComment> CreateRegionCommentAsync(
        Guid designId, double anchorX, double anchorY, Guid authorId, string body, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);

        var design = await RequireDesignAsync(designId, ct);
        await RequireCommenterAccessAsync(design, authorId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var comment = new DesignComment
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            DesignId = designId,
            AnchorNodeId = null,
            AnchorX = anchorX,
            AnchorY = anchorY,
            AuthorId = authorId,
            Body = body.Trim(),
            Resolved = false,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var saved = await _repository.AddCommentAsync(comment, ct);

        await SafeAuditAsync(design.OrganizationId, authorId, "Studio.Comment.Created",
            $"Created comment {saved.Id} anchored to region ({anchorX}, {anchorY}) on design {designId}", ct);

        _logger.LogInformation("Created region comment {CommentId} on design {DesignId}", saved.Id, designId);
        return saved;
    }

    // ---------------------------------------------------------------- Replies (AC 13.2, 13.9)

    public async Task<CommentReply> ReplyAsync(Guid commentId, Guid authorId, string body, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);

        var comment = await _repository.GetCommentAsync(commentId, ct)
            ?? throw new NotFoundException("Comment", commentId);

        var design = await RequireDesignAsync(comment.DesignId, ct);
        await RequireCommenterAccessAsync(design, authorId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var reply = new CommentReply
        {
            Id = Guid.NewGuid(),
            OrganizationId = comment.OrganizationId,
            CommentId = commentId,
            AuthorId = authorId,
            Body = body.Trim(),
            // Chronological ordering is by CreatedAt; monotonic UTC capture preserves append order.
            CreatedAt = now,
        };

        var saved = await _repository.AddReplyAsync(reply, ct);

        _logger.LogInformation("Appended reply {ReplyId} to comment {CommentId}", saved.Id, commentId);
        return saved;
    }

    // ---------------------------------------------------------------- Resolve / reopen (AC 13.4, 13.5)

    public async Task<DesignComment> ResolveAsync(Guid commentId, CancellationToken ct = default)
        => await SetResolvedAsync(commentId, resolved: true, ct);

    public async Task<DesignComment> ReopenAsync(Guid commentId, CancellationToken ct = default)
        => await SetResolvedAsync(commentId, resolved: false, ct);

    private async Task<DesignComment> SetResolvedAsync(Guid commentId, bool resolved, CancellationToken ct)
    {
        var comment = await _repository.GetCommentAsync(commentId, ct)
            ?? throw new NotFoundException("Comment", commentId);

        comment.Resolved = resolved;
        comment.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
        await _repository.UpdateCommentAsync(comment, ct);

        _logger.LogInformation("Set comment {CommentId} resolved={Resolved}", commentId, resolved);
        return comment;
    }

    public Task<DesignComment?> GetCommentAsync(Guid commentId, CancellationToken ct = default)
        => _repository.GetCommentAsync(commentId, ct);

    public async Task<IReadOnlyList<DesignComment>> GetCommentsAsync(
        Guid designId, bool includeResolved = false, CancellationToken ct = default)
        => await _repository.GetCommentsByDesignAsync(designId, includeResolved, ct);

    // ---------------------------------------------------------------- Review flow (AC 13.6–13.8)

    public async Task<ReviewState> SubmitForReviewAsync(
        Guid designId, IReadOnlyList<Guid> requestedReviewers, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requestedReviewers);

        var design = await RequireDesignAsync(designId, ct);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var state = await _repository.GetReviewStateAsync(designId, ct);
        if (state is null)
        {
            state = new ReviewState
            {
                Id = Guid.NewGuid(),
                OrganizationId = design.OrganizationId,
                DesignId = designId,
                Status = ReviewStatus.None,
            };
            ReviewStateMachine.Submit(state, requestedReviewers, now);
            state = await _repository.AddReviewStateAsync(state, ct);
        }
        else
        {
            ReviewStateMachine.Submit(state, requestedReviewers, now);
            await _repository.UpdateReviewStateAsync(state, ct);
        }

        await SafeAuditAsync(design.OrganizationId, design.CreatedBy, "Studio.Review.Submitted",
            $"Submitted design {designId} for review with {state.RequestedReviewers.Count} reviewer(s)", ct);

        _logger.LogInformation("Design {DesignId} submitted for review ({ReviewerCount} reviewers)",
            designId, state.RequestedReviewers.Count);
        return state;
    }

    public async Task<ReviewState> ApproveAsync(Guid designId, Guid reviewerId, CancellationToken ct = default)
    {
        var (design, state) = await RequireInReviewAsync(designId, ct);

        ReviewStateMachine.Approve(state, reviewerId, _timeProvider.GetUtcNow().UtcDateTime);
        await _repository.UpdateReviewStateAsync(state, ct);

        await SafeAuditAsync(design.OrganizationId, reviewerId, "Studio.Review.Approved",
            $"Reviewer {reviewerId} approved design {designId}; status is now {state.Status}", ct);

        _logger.LogInformation("Reviewer {ReviewerId} approved design {DesignId}; status={Status}",
            reviewerId, designId, state.Status);
        return state;
    }

    public async Task<ReviewState> RequestChangesAsync(Guid designId, Guid reviewerId, CancellationToken ct = default)
    {
        var (design, state) = await RequireInReviewAsync(designId, ct);

        ReviewStateMachine.RequestChanges(state, reviewerId, _timeProvider.GetUtcNow().UtcDateTime);
        await _repository.UpdateReviewStateAsync(state, ct);

        await SafeAuditAsync(design.OrganizationId, reviewerId, "Studio.Review.ChangesRequested",
            $"Reviewer {reviewerId} requested changes on design {designId}", ct);

        _logger.LogInformation("Reviewer {ReviewerId} requested changes on design {DesignId}", reviewerId, designId);
        return state;
    }

    public Task<ReviewState?> GetReviewStateAsync(Guid designId, CancellationToken ct = default)
        => _repository.GetReviewStateAsync(designId, ct);

    // ---------------------------------------------------------------- Helpers

    private async Task<InfraDesign> RequireDesignAsync(Guid designId, CancellationToken ct)
        => await _designRepository.GetByIdAsync(designId, ct)
           ?? throw new NotFoundException("Design", designId);

    private async Task<(InfraDesign Design, ReviewState State)> RequireInReviewAsync(Guid designId, CancellationToken ct)
    {
        var design = await RequireDesignAsync(designId, ct);
        var state = await _repository.GetReviewStateAsync(designId, ct);
        if (state is null || state.Status == ReviewStatus.None)
            throw new DomainValidationException($"Design '{designId}' is not currently in review.");

        return (design, state);
    }

    /// <summary>
    /// Enforces at-least-commenter access (AC 13.9). The Design owner is an implicit admin; every
    /// other user must hold a collaborator grant of at least <see cref="DesignRole.Commenter"/>.
    /// </summary>
    private async Task RequireCommenterAccessAsync(InfraDesign design, Guid userId, CancellationToken ct)
    {
        if (design.CreatedBy == userId)
            return; // owner holds implicit admin access

        var role = await _repository.GetCollaboratorRoleAsync(design.Id, userId, ct);
        if (role is null || !role.Value.HasAtLeast(DesignRole.Commenter))
        {
            throw new UnauthorizedAccessException(
                $"User '{userId}' requires at least commenter access to design '{design.Id}' to comment.");
        }
    }

    private async Task SafeAuditAsync(Guid orgId, Guid userId, string operation, string message, CancellationToken ct)
    {
        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                UserId = userId.ToString(),
                Operation = operation,
                Outcome = "success",
                Details = new Dictionary<string, object> { ["message"] = message },
                Timestamp = _timeProvider.GetUtcNow().UtcDateTime,
            }, ct);
        }
        catch (Exception ex)
        {
            // Auditing must never fail the primary operation.
            _logger.LogWarning(ex, "Failed to write audit entry for {Operation}", operation);
        }
    }
}
