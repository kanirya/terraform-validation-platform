namespace TerraformValidation.Domain.Entities;

public class Team
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public Organization Organization { get; set; } = null!;
    public List<TeamMember> Members { get; set; } = new();
    public List<TeamWorkspaceAccess> WorkspaceAccess { get; set; } = new();
}
