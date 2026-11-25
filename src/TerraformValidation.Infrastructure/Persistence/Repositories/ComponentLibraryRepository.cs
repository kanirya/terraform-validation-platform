using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository over the reusable-component/library tables. Shares the scoped
/// <see cref="PlatformDbContext"/> so writes participate in the ambient unit of work and any
/// transactional-outbox rows enqueued alongside them (Requirements 11.1–11.8).
/// </summary>
public sealed class ComponentLibraryRepository : IComponentLibraryRepository
{
    private readonly PlatformDbContext _db;

    public ComponentLibraryRepository(PlatformDbContext db)
        => _db = db ?? throw new ArgumentNullException(nameof(db));

    // ---- Component ----

    public Task<Component?> GetComponentAsync(Guid componentId, CancellationToken ct = default)
        => _db.Components
            .Include(c => c.Variants)
            .FirstOrDefaultAsync(c => c.Id == componentId, ct);

    public async Task<Component> AddComponentAsync(Component component, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(component);
        _db.Components.Add(component);
        await _db.SaveChangesAsync(ct);
        return component;
    }

    public async Task UpdateComponentAsync(Component component, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(component);
        _db.Components.Update(component);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Component instances ----

    public Task<ComponentInstance?> GetInstanceAsync(Guid instanceId, CancellationToken ct = default)
        => _db.ComponentInstances.FirstOrDefaultAsync(i => i.Id == instanceId, ct);

    public Task<List<ComponentInstance>> GetInstancesByComponentAsync(Guid componentId, CancellationToken ct = default)
        => _db.ComponentInstances
            .Where(i => i.ComponentId == componentId)
            .ToListAsync(ct);

    public async Task<ComponentInstance> AddInstanceAsync(ComponentInstance instance, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        _db.ComponentInstances.Add(instance);
        await _db.SaveChangesAsync(ct);
        return instance;
    }

    public async Task UpdateInstanceAsync(ComponentInstance instance, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        _db.ComponentInstances.Update(instance);
        await _db.SaveChangesAsync(ct);
    }

    // ---- Library ----

    public Task<Library?> GetLibraryAsync(Guid libraryId, CancellationToken ct = default)
        => _db.Libraries.FirstOrDefaultAsync(l => l.Id == libraryId, ct);

    public Task<Library?> FindLibraryAsync(Guid orgId, LibraryScope scope, Guid? teamId, CancellationToken ct = default)
        => _db.Libraries.FirstOrDefaultAsync(
            l => l.OrganizationId == orgId && l.Scope == scope && l.TeamId == teamId, ct);

    public async Task<Library> AddLibraryAsync(Library library, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        _db.Libraries.Add(library);
        await _db.SaveChangesAsync(ct);
        return library;
    }

    // ---- Library versions ----

    public Task<LibraryVersion?> GetLibraryVersionAsync(Guid versionId, CancellationToken ct = default)
        => _db.LibraryVersions.FirstOrDefaultAsync(v => v.Id == versionId, ct);

    public Task<List<LibraryVersion>> GetVersionsByComponentAsync(Guid componentId, CancellationToken ct = default)
        => _db.LibraryVersions
            .Where(v => v.ComponentId == componentId)
            .OrderBy(v => v.PublishedAt)
            .ToListAsync(ct);

    public async Task<LibraryVersion> AddLibraryVersionAsync(LibraryVersion version, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(version);
        _db.LibraryVersions.Add(version);
        await _db.SaveChangesAsync(ct);
        return version;
    }

    public Task SaveChangesAsync(CancellationToken ct = default)
        => _db.SaveChangesAsync(ct);
}
