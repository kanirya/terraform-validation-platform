using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface IArtifactRepository
{
    Task<PlanArtifact> AddAsync(PlanArtifact artifact, CancellationToken ct = default);
    Task<PlanArtifact?> GetByRunIdAsync(Guid runId, CancellationToken ct = default);
    Task DeleteByRunIdAsync(Guid runId, CancellationToken ct = default);
}
