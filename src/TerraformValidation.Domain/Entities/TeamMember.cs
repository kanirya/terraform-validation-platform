namespace TerraformValidation.Domain.Entities;

public class TeamMember
{
    public Guid Id { get; set; }
    public Guid TeamId { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = "member"; // "manager", "member"
    public DateTime JoinedAt { get; set; }

    // Navigation
    public Team Team { get; set; } = null!;
    public AppUser User { get; set; } = null!;
}
