namespace TerraformValidation.Domain.Entities;

public class OrganizationMember
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = "viewer"; // "admin", "manager", "operator", "viewer"
    public DateTime JoinedAt { get; set; }

    // Navigation
    public Organization Organization { get; set; } = null!;
    public AppUser User { get; set; } = null!;
}
