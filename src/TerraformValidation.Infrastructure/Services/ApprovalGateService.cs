using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Validates approval collection against the configured minimum approver counts for a
/// promotion's target environment tier (Requirements 8.3, 8.4).
/// </summary>
public class ApprovalGateService : IApprovalGateService
{
    private readonly IPromotionRepository _promotionRepo;
    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly IEnvironmentService _environmentService;

    public ApprovalGateService(
        IPromotionRepository promotionRepo,
        IWorkspaceRepository workspaceRepo,
        IEnvironmentService environmentService)
    {
        _promotionRepo = promotionRepo;
        _workspaceRepo = workspaceRepo;
        _environmentService = environmentService;
    }

    public async Task<bool> HasSufficientApprovalsAsync(Guid promotionId, CancellationToken ct = default)
    {
        var promotion = await _promotionRepo.GetByIdAsync(promotionId, ct)
            ?? throw new NotFoundException("Promotion", promotionId);

        // A rejected promotion can never be considered sufficiently approved.
        if (promotion.Status == "rejected")
            return false;

        var approvals = promotion.Approvals.Count(a => a.Decision == "approved");
        var required = await GetRequiredApproversAsync(promotion.TargetWorkspaceId, promotion.TargetEnvironment, ct);
        return approvals >= required;
    }

    public async Task<List<Guid>> GetPendingReviewersAsync(Guid promotionId, CancellationToken ct = default)
    {
        var promotion = await _promotionRepo.GetByIdAsync(promotionId, ct)
            ?? throw new NotFoundException("Promotion", promotionId);

        // Reviewers are not pre-assigned via a roster; any authorized operator/admin may review.
        // The pending set is therefore represented by the count of approvals still required,
        // expressed as placeholder reviewer slots so callers can render outstanding gate status.
        var required = await GetRequiredApproversAsync(promotion.TargetWorkspaceId, promotion.TargetEnvironment, ct);
        var collected = promotion.Approvals.Count(a => a.Decision == "approved");
        var outstanding = Math.Max(0, required - collected);

        return Enumerable.Range(0, outstanding).Select(_ => Guid.Empty).ToList();
    }

    private async Task<int> GetRequiredApproversAsync(Guid targetWorkspaceId, string targetEnvironment, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(targetWorkspaceId, ct);
        var orgId = workspace?.OrganizationId ?? Guid.Empty;
        return await _environmentService.GetRequiredApproversAsync(orgId, targetEnvironment, ct);
    }
}
