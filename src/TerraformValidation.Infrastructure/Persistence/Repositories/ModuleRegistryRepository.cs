using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class ModuleRegistryRepository : IModuleRegistryRepository
{
    private readonly PlatformDbContext _db;

    public ModuleRegistryRepository(PlatformDbContext db) => _db = db;

    public async Task<RegistryModule?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.RegistryModules.FirstOrDefaultAsync(m => m.Id == id, ct);
    }

    public async Task<RegistryModule?> GetByNameAsync(Guid orgId, string @namespace, string name, string provider, CancellationToken ct = default)
    {
        return await _db.RegistryModules.FirstOrDefaultAsync(
            m => m.OrganizationId == orgId
              && m.Namespace == @namespace
              && m.Name == name
              && m.Provider == provider, ct);
    }

    public async Task<(List<RegistryModule> Items, int Total)> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default)
    {
        var baseQuery = _db.RegistryModules
            .Where(m => m.OrganizationId == orgId);

        if (!string.IsNullOrWhiteSpace(query))
        {
            baseQuery = baseQuery.Where(m =>
                m.Name.Contains(query) ||
                m.Namespace.Contains(query) ||
                m.Provider.Contains(query) ||
                (m.Description != null && m.Description.Contains(query)));
        }

        var total = await baseQuery.CountAsync(ct);

        var items = await baseQuery
            .OrderByDescending(m => m.UpdatedAt)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<RegistryModule> AddAsync(RegistryModule module, CancellationToken ct = default)
    {
        _db.RegistryModules.Add(module);
        await _db.SaveChangesAsync(ct);
        return module;
    }

    public async Task UpdateAsync(RegistryModule module, CancellationToken ct = default)
    {
        _db.RegistryModules.Update(module);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.RegistryModules.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (entity is not null)
        {
            _db.RegistryModules.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }
}
