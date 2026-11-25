namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A saved VCS provider connection (GitHub or Azure DevOps).
/// Stored globally — reusable across workspaces.
/// </summary>
public class VcsProvider
{
    public Guid Id { get; set; }
    public Guid? PlatformOrganizationId { get; set; } // scoped to platform org
    public string Name { get; set; } = null!; // e.g. "My GitHub", "EthosRisk Azure DevOps"
    public string Provider { get; set; } = null!; // "github" or "azuredevops"
    public string PersonalAccessToken { get; set; } = null!;
    public string? OrganizationName { get; set; } // for Azure DevOps
    public string? GitHubUsername { get; set; } // auto-detected from API
    public bool IsConnected { get; set; }
    public string? LastError { get; set; }
    public DateTime? LastTestedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
