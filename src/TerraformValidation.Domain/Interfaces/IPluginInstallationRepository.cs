using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

/// <summary>
/// Persistence gateway for <see cref="PluginInstallation"/> rows. A plugin is installed at most
/// once per organization, and every read/write is org-scoped by the ambient RLS session so a
/// plugin installed for one organization is never visible to another (Requirements 16.7, 16.8).
/// </summary>
public interface IPluginInstallationRepository
{
    /// <summary>Returns a single installation by id, or <c>null</c> when it does not exist.</summary>
    Task<PluginInstallation?> GetByIdAsync(Guid installationId, CancellationToken ct = default);

    /// <summary>
    /// Returns the installation of a given marketplace plugin within an organization, or
    /// <c>null</c> when that plugin is not installed for the organization.
    /// </summary>
    Task<PluginInstallation?> FindByMarketplaceIdAsync(Guid orgId, string marketplaceId, CancellationToken ct = default);

    /// <summary>Returns every plugin installed for an organization, ordered by install time.</summary>
    Task<List<PluginInstallation>> ListByOrgAsync(Guid orgId, CancellationToken ct = default);

    /// <summary>Persists a new installation and returns the stored entity.</summary>
    Task<PluginInstallation> AddAsync(PluginInstallation installation, CancellationToken ct = default);

    /// <summary>Removes an installation.</summary>
    Task RemoveAsync(PluginInstallation installation, CancellationToken ct = default);
}
