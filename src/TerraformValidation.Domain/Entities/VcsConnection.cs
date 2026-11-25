namespace TerraformValidation.Domain.Entities;

public class VcsConnection
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Provider { get; set; } = null!; // "github" or "azuredevops"
    public string RepositoryUrl { get; set; } = null!; // e.g. "https://github.com/org/repo"
    public string Branch { get; set; } = "main";
    public string? TerraformDirectory { get; set; } // subdirectory within repo, e.g. "infra/"
    public string? TfvarsPath { get; set; } // relative path to tfvars file within repo
    public string PersonalAccessToken { get; set; } = null!; // encrypted PAT
    public string? OrganizationName { get; set; } // for Azure DevOps
    public string? ProjectName { get; set; } // for Azure DevOps
    public string? LastCommitSha { get; set; }
    public string? LastSyncError { get; set; }
    public DateTime? LastSyncedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public WorkspaceEntity Workspace { get; set; } = null!;
}
