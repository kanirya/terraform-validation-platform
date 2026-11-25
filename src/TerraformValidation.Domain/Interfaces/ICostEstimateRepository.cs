using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface ICostEstimateRepository
{
    Task<CostEstimate?> GetByRunIdAsync(Guid runId, CancellationToken ct = default);
    Task<List<CostEstimate>> GetByWorkspaceAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default);
    Task<CostEstimate> AddAsync(CostEstimate estimate, CancellationToken ct = default);
}
