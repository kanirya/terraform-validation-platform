namespace TerraformValidation.Domain.Entities;

public class WorkspaceEntity
{
    public Guid Id { get; set; }
    public Guid? OrganizationId { get; set; }
    public Guid? TeamId { get; set; }
    public string Name { get; set; } = null!;
    public string TerraformDirectoryPath { get; set; } = null!;
    public string TfvarsFilePath { get; set; } = null!;
    public string EnvironmentName { get; set; } = null!;
    public string SourceType { get; set; } = "local"; // "local", "github", "azuredevops"
    public bool IsLocked { get; set; }
    public string? LockedBy { get; set; } // run ID that locked it
    public DateTime? LockedAt { get; set; }
    public List<string> Tags { get; set; } = new();
    public string EnvironmentTier { get; set; } = "development"; // development, staging, production
    public Guid? PromotionTargetWorkspaceId { get; set; } // linked workspace for promotion pipeline

    // Auto-cleanup of idle development workspaces (Requirement 7.3, 7.4).
    public bool IsArchived { get; set; }
    public DateTime? ArchivedAt { get; set; }
    // When the "pending archival" warning notification was last sent, used to avoid duplicate
    // notifications and to reset once workspace activity resumes.
    public DateTime? ArchivalNotifiedAt { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public VcsConnection? VcsConnection { get; set; }
}
