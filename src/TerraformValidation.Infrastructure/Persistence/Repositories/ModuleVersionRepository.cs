using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class ModuleVersionRepository : IModuleVersionRepository
{
    private readonly PlatformDbContext _db;

    public ModuleVersionRepository(PlatformDbContext db) => _db = db;

    public async Task<RegistryModuleVersion?> GetAsync(Guid moduleId, string version, CancellationToken ct = default)
    {
        return await _db.RegistryModuleVersions
            .FirstOrDefaultAsync(v => v.ModuleId == moduleId && v.Version == version, ct);
    }

    public async Task<List<RegistryModuleVersion>> GetAllForModuleAsync(Guid moduleId, CancellationToken ct = default)
    {
        return await _db.RegistryModuleVersions
            .Where(v => v.ModuleId == moduleId)
            .OrderByDescending(v => v.PublishedAt)
            .ToListAsync(ct);
    }

    public async Task<RegistryModuleVersion> AddAsync(RegistryModuleVersion version, CancellationToken ct = default)
    {
        _db.RegistryModuleVersions.Add(version);
        await _db.SaveChangesAsync(ct);
        return version;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.RegistryModuleVersions.FirstOrDefaultAsync(v => v.Id == id, ct);
        if (entity is not null)
        {
            _db.RegistryModuleVersions.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task IncrementDownloadCountAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.RegistryModuleVersions.FirstOrDefaultAsync(v => v.Id == id, ct);
        if (entity is not null)
        {
            entity.DownloadCount++;
            await _db.SaveChangesAsync(ct);
        }
    }
}
