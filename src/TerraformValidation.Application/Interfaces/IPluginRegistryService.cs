using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Org-scoped registry for marketplace plugins (Requirement 16). An administrator installs a plugin
/// for an organization together with the least-privilege set of capabilities explicitly granted to
/// it; the installation is visible only to that organization's users (AC 16.7). Uninstalling removes
/// the installation so its registered node types, panels, and commands are no longer available
/// (AC 16.8). Capability requests made by a running plugin are mediated by the
/// <see cref="ICapabilityBroker"/>.
/// </summary>
public interface IPluginRegistryService
{
    /// <summary>
    /// Installs a marketplace plugin for an organization, recording exactly the capabilities the
    /// administrator explicitly grants (least privilege — anything not listed is denied at request
    /// time). The plugin becomes available only to the owning organization. (AC 16.7, 27.6)
    /// </summary>
    /// <exception cref="InvalidOperationException">The plugin is already installed for the organization.</exception>
    Task<PluginInstallation> InstallForOrgAsync(
        Guid orgId,
        string marketplaceId,
        string name,
        IReadOnlyCollection<string> grantedCapabilities,
        Guid installedBy,
        CancellationToken ct = default);

    /// <summary>
    /// Uninstalls a plugin, removing its installation record so its registered node types, panels,
    /// and commands are removed from the organization's Studio sessions. (AC 16.8)
    /// </summary>
    /// <exception cref="InvalidOperationException">The installation does not exist.</exception>
    Task UninstallAsync(Guid installationId, Guid uninstalledBy, CancellationToken ct = default);

    /// <summary>Lists every plugin installed for an organization.</summary>
    Task<IReadOnlyList<PluginInstallation>> ListForOrgAsync(Guid orgId, CancellationToken ct = default);
}
