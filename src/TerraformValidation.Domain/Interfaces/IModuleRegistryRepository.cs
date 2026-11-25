using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface IModuleRegistryRepository
{
    Task<RegistryModule?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<RegistryModule?> GetByNameAsync(Guid orgId, string @namespace, string name, string provider, CancellationToken ct = default);
    Task<(List<RegistryModule> Items, int Total)> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default);
    Task<RegistryModule> AddAsync(RegistryModule module, CancellationToken ct = default);
    Task UpdateAsync(RegistryModule module, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public interface IModuleVersionRepository
{
    Task<RegistryModuleVersion?> GetAsync(Guid moduleId, string version, CancellationToken ct = default);
    Task<List<RegistryModuleVersion>> GetAllForModuleAsync(Guid moduleId, CancellationToken ct = default);
    Task<RegistryModuleVersion> AddAsync(RegistryModuleVersion version, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task IncrementDownloadCountAsync(Guid id, CancellationToken ct = default);
}
