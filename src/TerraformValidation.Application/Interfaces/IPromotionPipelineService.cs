using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IPromotionPipelineService
{
    Task<Promotion> InitiatePromotionAsync(Guid sourceRunId, Guid targetWorkspaceId, Guid initiatedBy, CancellationToken ct = default);
    Task<Promotion> ApproveAsync(Guid promotionId, Guid approverId, CancellationToken ct = default);
    Task<Promotion> RejectAsync(Guid promotionId, Guid rejecterId, string reason, CancellationToken ct = default);
    Task<List<Promotion>> GetPromotionChainAsync(Guid runId, CancellationToken ct = default);
    Task<List<Promotion>> GetWorkspacePromotionsAsync(Guid workspaceId, CancellationToken ct = default);
}

public interface IEnvironmentService
{
    Task<TimeSpan> GetLockTimeoutAsync(string environmentTier, CancellationToken ct = default);
    Task<int> GetRequiredApproversAsync(Guid orgId, string environmentTier, CancellationToken ct = default);
    Task<bool> RequiresApprovalAsync(string environmentTier, CancellationToken ct = default);

    /// <summary>
    /// Automatically releases locks on development workspaces whose lock age exceeds the
    /// development lock timeout (10 minutes). Returns the number of locks released.
    /// </summary>
    Task<int> ReleaseExpiredDevelopmentLocksAsync(CancellationToken ct = default);
}

public interface IApprovalGateService
{
    Task<bool> HasSufficientApprovalsAsync(Guid promotionId, CancellationToken ct = default);
    Task<List<Guid>> GetPendingReviewersAsync(Guid promotionId, CancellationToken ct = default);
}
