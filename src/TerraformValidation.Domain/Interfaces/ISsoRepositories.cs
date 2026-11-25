using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface ISsoConfigurationRepository
{
    Task<SsoConfiguration?> GetByOrgAsync(Guid orgId, CancellationToken ct = default);
    Task<SsoConfiguration> UpsertAsync(SsoConfiguration config, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public interface IGroupMappingRepository
{
    Task<List<GroupMapping>> GetByOrgAsync(Guid orgId, CancellationToken ct = default);
    Task<List<GroupMapping>> GetByGroupNameAsync(Guid orgId, string idpGroupName, CancellationToken ct = default);
    Task<GroupMapping> AddAsync(GroupMapping mapping, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}
