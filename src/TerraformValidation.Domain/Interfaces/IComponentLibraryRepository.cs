using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Interfaces;

/// <summary>
/// Persistence gateway for the reusable-component/library aggregate:
/// <see cref="Component"/>, <see cref="ComponentInstance"/>, <see cref="Library"/> and
/// <see cref="LibraryVersion"/>. Reads and writes are org-scoped by the ambient RLS session
/// (Requirements 11.1–11.8, 23.2).
/// </summary>
public interface IComponentLibraryRepository
{
    // ---- Component ----
    Task<Component?> GetComponentAsync(Guid componentId, CancellationToken ct = default);
    Task<Component> AddComponentAsync(Component component, CancellationToken ct = default);
    Task UpdateComponentAsync(Component component, CancellationToken ct = default);

    // ---- Component instances ----
    Task<ComponentInstance?> GetInstanceAsync(Guid instanceId, CancellationToken ct = default);
    Task<List<ComponentInstance>> GetInstancesByComponentAsync(Guid componentId, CancellationToken ct = default);
    Task<ComponentInstance> AddInstanceAsync(ComponentInstance instance, CancellationToken ct = default);
    Task UpdateInstanceAsync(ComponentInstance instance, CancellationToken ct = default);

    // ---- Library ----
    Task<Library?> GetLibraryAsync(Guid libraryId, CancellationToken ct = default);

    /// <summary>Finds the single library for a scope (org-wide, or a specific team), if one exists.</summary>
    Task<Library?> FindLibraryAsync(Guid orgId, LibraryScope scope, Guid? teamId, CancellationToken ct = default);
    Task<Library> AddLibraryAsync(Library library, CancellationToken ct = default);

    // ---- Library versions ----
    Task<LibraryVersion?> GetLibraryVersionAsync(Guid versionId, CancellationToken ct = default);
    Task<List<LibraryVersion>> GetVersionsByComponentAsync(Guid componentId, CancellationToken ct = default);
    Task<LibraryVersion> AddLibraryVersionAsync(LibraryVersion version, CancellationToken ct = default);

    /// <summary>
    /// Flushes pending changes tracked on the shared unit of work. Used to commit outbox rows
    /// enqueued alongside notification writes in the same transaction (Requirements 6.1, 11.8).
    /// </summary>
    Task SaveChangesAsync(CancellationToken ct = default);
}
