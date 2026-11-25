namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Defines what permissions a team has on a specific workspace.
/// </summary>
public class TeamWorkspaceAccess
{
    public Guid Id { get; set; }
    public Guid TeamId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string AccessLevel { get; set; } = "read"; // "admin", "write", "plan", "read"
    // Granular permissions (override access level)
    public bool CanPlan { get; set; } = true;
    public bool CanApply { get; set; }
    public bool CanDestroy { get; set; }
    public bool CanManageVariables { get; set; }
    public bool CanManageSettings { get; set; }
    public bool CanDelete { get; set; }
    public DateTime CreatedAt { get; set; }

    // Navigation
    public Team Team { get; set; } = null!;
    public WorkspaceEntity Workspace { get; set; } = null!;
}
