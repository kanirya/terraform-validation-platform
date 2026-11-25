namespace TerraformValidation.Domain.Entities;

public class Organization
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public string Slug { get; set; } = null!; // URL-friendly name
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public bool Require2FA { get; set; }

    // Navigation
    public List<Team> Teams { get; set; } = new();
    public List<OrganizationMember> Members { get; set; } = new();
}
