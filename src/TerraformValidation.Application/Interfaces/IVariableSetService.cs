using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IVariableSetService
{
    Task<VariableSet> CreateAsync(Guid orgId, string name, string? description, string scope, CancellationToken ct = default);
    Task<VariableSet?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<VariableSet>> ListByOrgAsync(Guid orgId, CancellationToken ct = default);
    Task<VariableSet> UpdateAsync(Guid id, string name, string? description, string scope, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<VariableSetVariable> AddVariableAsync(Guid setId, string key, string value, string? description, string category, bool sensitive, CancellationToken ct = default);
    Task<VariableSetVariable> UpdateVariableAsync(Guid setId, Guid varId, string? value, string? description, bool? sensitive, CancellationToken ct = default);
    Task RemoveVariableAsync(Guid setId, Guid varId, CancellationToken ct = default);
    Task AssignWorkspaceAsync(Guid setId, Guid workspaceId, CancellationToken ct = default);
    Task UnassignWorkspaceAsync(Guid setId, Guid workspaceId, CancellationToken ct = default);
    Task<List<VariableSet>> GetApplicableForWorkspaceAsync(Guid workspaceId, Guid orgId, CancellationToken ct = default);
}
