using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Services;

public class PromotionPipelineService : IPromotionPipelineService
{
    private readonly IPromotionRepository _promotionRepo;
    private readonly IRunRepository _runRepo;
    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly IEnvironmentService _environmentService;
    private readonly INotificationService _notifications;

    public PromotionPipelineService(
        IPromotionRepository promotionRepo,
        IRunRepository runRepo,
        IWorkspaceRepository workspaceRepo,
        IEnvironmentService environmentService,
        INotificationService notifications)
    {
        _promotionRepo = promotionRepo;
        _runRepo = runRepo;
        _workspaceRepo = workspaceRepo;
        _environmentService = environmentService;
        _notifications = notifications;
    }

    public async Task<Promotion> InitiatePromotionAsync(Guid sourceRunId, Guid targetWorkspaceId, Guid initiatedBy, CancellationToken ct = default)
    {
        var run = await _runRepo.FindByIdAsync(sourceRunId, ct)
            ?? throw new NotFoundException("Run", sourceRunId);

        // Requirement 8.1: only successfully applied runs can be promoted.
        if (run.ApplyStatus != "success")
            throw new DomainValidationException("Source run must be successfully applied before promotion");

        // A promotion target workspace must be configured (Error Handling: 400 when missing).
        var targetWorkspace = await _workspaceRepo.GetByIdAsync(targetWorkspaceId, ct)
            ?? throw new DomainValidationException("Promotion target workspace is not configured");

        // Reject concurrent promotions: only one pending promotion per target workspace.
        var existing = await _promotionRepo.GetByWorkspaceAsync(targetWorkspaceId, ct);
        if (existing.Any(p => p.TargetWorkspaceId == targetWorkspaceId && p.Status == "pending"))
            throw new ConflictException("A promotion is already pending for the target workspace");

        var targetTier = NormalizeTier(targetWorkspace.EnvironmentTier);

        // Requirement 8.2: create a new run in the target workspace using the SAME Terraform
        // configuration version (source reference + terraform/provider versions), targeting the
        // environment associated with the target workspace tier.
        var targetRun = new Run
        {
            Id = Guid.NewGuid(),
            WorkspaceId = targetWorkspaceId,
            CorrelationId = Guid.NewGuid(),
            Environment = MapTierToEnvironment(targetTier, run.Environment),
            Status = RunStatus.Queued,
            CurrentStage = PipelineStage.Queued,
            ExecutionMode = ExecutionMode.PlanOnly,
            TerraformVersion = run.TerraformVersion,
            ProviderVersions = run.ProviderVersions,
            SourceRef = run.SourceRef, // same configuration version
            InitiatedBy = initiatedBy.ToString(),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            ApplyStatus = "pending"
        };
        await _runRepo.AddAsync(targetRun, ct);

        // Requirement 8.7: record the full promotion chain via source/target run IDs.
        var promotion = new Promotion
        {
            Id = Guid.NewGuid(),
            SourceRunId = sourceRunId,
            TargetRunId = targetRun.Id,
            SourceWorkspaceId = run.WorkspaceId ?? Guid.Empty,
            TargetWorkspaceId = targetWorkspaceId,
            SourceEnvironment = run.Environment.Value,
            TargetEnvironment = targetTier,
            Status = "pending",
            InitiatedBy = initiatedBy,
            CreatedAt = DateTime.UtcNow
        };

        // Requirement 8.3 / 7.6: development targets skip approval gates and auto-transition.
        if (!await _environmentService.RequiresApprovalAsync(targetTier, ct))
        {
            promotion.Status = "approved";
            await TransitionTargetRunToApplyAsync(targetRun, ct);
        }

        var saved = await _promotionRepo.AddAsync(promotion, ct);

        // Requirements 8.8 / 2.4: a promotion pending approval notifies the designated reviewers.
        // The notification is delivered through the shared notification pipeline, which fans out to
        // the web SSE stream and the desktop system tray consumer.
        if (saved.Status == "pending")
            await NotifyReviewersOfPendingApprovalAsync(saved, targetWorkspace, ct);

        return saved;
    }

    public async Task<Promotion> ApproveAsync(Guid promotionId, Guid approverId, CancellationToken ct = default)
    {
        var promotion = await _promotionRepo.GetByIdAsync(promotionId, ct)
            ?? throw new NotFoundException("Promotion", promotionId);

        if (promotion.Status != "pending")
            throw new DomainValidationException($"Promotion is '{promotion.Status}', cannot approve");

        // Reviewer validation: a reviewer may only cast a single decision per promotion.
        if (promotion.Approvals.Any(a => a.ReviewerId == approverId))
            throw new DomainValidationException("Reviewer has already recorded a decision for this promotion");

        promotion.Approvals.Add(new PromotionApproval
        {
            Id = Guid.NewGuid(),
            PromotionId = promotionId,
            ReviewerId = approverId,
            Decision = "approved",
            Timestamp = DateTime.UtcNow
        });

        var approvalCount = promotion.Approvals.Count(a => a.Decision == "approved");
        var orgId = await ResolveOrganizationIdAsync(promotion.TargetWorkspaceId, ct);
        var required = await _environmentService.GetRequiredApproversAsync(orgId, promotion.TargetEnvironment, ct);

        // Requirement 8.5: once all required approvals are collected, transition run to apply.
        if (approvalCount >= required)
        {
            promotion.Status = "approved";
            if (promotion.TargetRunId is { } targetRunId)
            {
                var targetRun = await _runRepo.FindByIdAsync(targetRunId, ct);
                if (targetRun is not null)
                    await TransitionTargetRunToApplyAsync(targetRun, ct);
            }
        }

        await _promotionRepo.UpdateAsync(promotion, ct);
        return promotion;
    }

    public async Task<Promotion> RejectAsync(Guid promotionId, Guid rejecterId, string reason, CancellationToken ct = default)
    {
        var promotion = await _promotionRepo.GetByIdAsync(promotionId, ct)
            ?? throw new NotFoundException("Promotion", promotionId);

        if (promotion.Status != "pending")
            throw new DomainValidationException($"Promotion is '{promotion.Status}', cannot reject");

        if (promotion.Approvals.Any(a => a.ReviewerId == rejecterId))
            throw new DomainValidationException("Reviewer has already recorded a decision for this promotion");

        promotion.Approvals.Add(new PromotionApproval
        {
            Id = Guid.NewGuid(),
            PromotionId = promotionId,
            ReviewerId = rejecterId,
            Decision = "rejected",
            Reason = reason,
            Timestamp = DateTime.UtcNow
        });

        // Requirement 8.6: any rejection marks the promotion rejected and notifies the initiator.
        promotion.Status = "rejected";
        await _promotionRepo.UpdateAsync(promotion, ct);
        await NotifyInitiatorOfRejectionAsync(promotion, reason, ct);

        return promotion;
    }

    public async Task<List<Promotion>> GetPromotionChainAsync(Guid runId, CancellationToken ct = default)
    {
        // Walk the chain forward from the supplied run using linked source/target run IDs.
        // The controller supplies a promotion id, so anchor at that promotion's source run and
        // gather every promotion touching the anchor's source and target workspaces.
        var promotion = await _promotionRepo.GetByIdAsync(runId, ct);
        var all = new List<Promotion>();

        if (promotion is not null)
        {
            runId = promotion.SourceRunId;
            all.AddRange(await _promotionRepo.GetByWorkspaceAsync(promotion.SourceWorkspaceId, ct));
            all.AddRange(await _promotionRepo.GetByWorkspaceAsync(promotion.TargetWorkspaceId, ct));
            all.Add(promotion);
            all = all.GroupBy(p => p.Id).Select(g => g.First()).ToList();
        }

        var chain = new List<Promotion>();
        var current = runId;
        var visited = new HashSet<Guid>();

        while (true)
        {
            var next = all.FirstOrDefault(p => p.SourceRunId == current);
            if (next == null || !visited.Add(next.Id)) break;
            chain.Add(next);
            if (next.TargetRunId == null) break;
            current = next.TargetRunId.Value;
        }

        return chain;
    }

    public async Task<List<Promotion>> GetWorkspacePromotionsAsync(Guid workspaceId, CancellationToken ct = default)
    {
        return await _promotionRepo.GetByWorkspaceAsync(workspaceId, ct);
    }

    private async Task TransitionTargetRunToApplyAsync(Run targetRun, CancellationToken ct)
    {
        // Move the target run into the apply phase using the same configuration.
        targetRun.ExecutionMode = ExecutionMode.LocalApply;
        targetRun.ApplyStatus = "pending";
        targetRun.ApplyStartedAt = DateTime.UtcNow;
        targetRun.UpdatedAt = DateTime.UtcNow;
        await _runRepo.UpdateAsync(targetRun, ct);
    }

    private async Task<Guid> ResolveOrganizationIdAsync(Guid workspaceId, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        return workspace?.OrganizationId ?? Guid.Empty;
    }

    private async Task NotifyReviewersOfPendingApprovalAsync(Promotion promotion, WorkspaceEntity targetWorkspace, CancellationToken ct)
    {
        var orgId = targetWorkspace.OrganizationId ?? Guid.Empty;
        var message = $"A promotion to {promotion.TargetEnvironment} is awaiting your approval.";

        await _notifications.CreateNotificationsForEventAsync(new NotificationEvent(
            EventType: "promotion.approval_requested",
            Title: "Promotion approval requested",
            Message: message,
            ResourceType: "promotion",
            ResourceId: promotion.Id,
            WorkspaceId: promotion.TargetWorkspaceId == Guid.Empty ? null : promotion.TargetWorkspaceId,
            OrganizationId: orgId == Guid.Empty ? null : orgId), ct);
    }

    private async Task NotifyInitiatorOfRejectionAsync(Promotion promotion, string reason, CancellationToken ct)
    {
        var orgId = await ResolveOrganizationIdAsync(promotion.TargetWorkspaceId, ct);
        var workspaceId = promotion.SourceWorkspaceId != Guid.Empty
            ? promotion.SourceWorkspaceId
            : promotion.TargetWorkspaceId;

        var message = string.IsNullOrWhiteSpace(reason)
            ? "Your promotion request was rejected."
            : $"Your promotion request was rejected: {reason}";

        await _notifications.CreateNotificationsForEventAsync(new NotificationEvent(
            EventType: "promotion.rejected",
            Title: "Promotion rejected",
            Message: message,
            ResourceType: "promotion",
            ResourceId: promotion.Id,
            WorkspaceId: workspaceId == Guid.Empty ? null : workspaceId,
            OrganizationId: orgId == Guid.Empty ? null : orgId), ct);
    }

    private static string NormalizeTier(string? tier) =>
        string.IsNullOrWhiteSpace(tier) ? "development" : tier.Trim().ToLowerInvariant();

    private static EnvironmentName MapTierToEnvironment(string tier, EnvironmentName fallback) => tier switch
    {
        "development" => EnvironmentName.Dev,
        "staging" => EnvironmentName.Staging,
        "production" => EnvironmentName.Prod,
        _ => fallback
    };
}
