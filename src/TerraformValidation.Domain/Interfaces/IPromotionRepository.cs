using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface IPromotionRepository
{
    Task<Promotion?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<Promotion>> GetByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default);
    Task<List<Promotion>> GetPendingByReviewerAsync(Guid reviewerId, CancellationToken ct = default);
    Task<Promotion> AddAsync(Promotion promotion, CancellationToken ct = default);
    Task UpdateAsync(Promotion promotion, CancellationToken ct = default);
}

public interface IEnvironmentConfigRepository
{
    Task<EnvironmentConfig?> GetByOrgAsync(Guid orgId, CancellationToken ct = default);
    Task<EnvironmentConfig> UpsertAsync(EnvironmentConfig config, CancellationToken ct = default);
}
