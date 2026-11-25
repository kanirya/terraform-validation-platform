namespace TerraformValidation.Domain.Entities;

public class AccessAuditLog
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Action { get; set; } = null!;
    public Guid ActorId { get; set; }
    public Guid? TargetUserId { get; set; }
    public Guid? TeamId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public string? Details { get; set; }
    public DateTime Timestamp { get; set; }

    // Navigation
    public Organization Organization { get; set; } = null!;
    public AppUser Actor { get; set; } = null!;
    public AppUser? TargetUser { get; set; }
    public Team? Team { get; set; }
    public WorkspaceEntity? Workspace { get; set; }
}
