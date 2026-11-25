using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IPolicySetRepository
{
    Task<List<PolicySet>> GetByOrgAsync(Guid organizationId, CancellationToken ct = default);
    Task<PolicySet?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<PolicySet>> GetApplicableForRunAsync(Guid organizationId, Guid? workspaceId, CancellationToken ct = default);
    Task<PolicySet> CreateAsync(PolicySet policySet, CancellationToken ct = default);
    Task UpdateAsync(PolicySet policySet, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}
