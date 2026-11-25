using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IPolicyEvaluationRepository
{
    Task SaveAsync(PolicyEvaluation evaluation, CancellationToken ct = default);
    Task<PolicyEvaluation?> GetByRunIdAsync(Guid runId, CancellationToken ct = default);
    Task UpdateOverrideAsync(Guid runId, string overrideBy, CancellationToken ct = default);
}
