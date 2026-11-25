namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Records that a marketplace plugin is installed for an organization, along with the
/// capabilities explicitly granted to it (least-privilege). Availability is scoped to
/// the owning organization. (Requirements 16.5, 16.7, 27.6)
/// </summary>
public class PluginInstallation
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }

    /// <summary>Marketplace identifier of the installed plugin.</summary>
    public string MarketplaceId { get; set; } = null!;

    public string Name { get; set; } = null!;

    /// <summary>JSON array of capabilities explicitly permitted for this plugin.</summary>
    public string GrantedCapabilitiesJson { get; set; } = "[]";

    public DateTime InstalledAt { get; set; }
}
