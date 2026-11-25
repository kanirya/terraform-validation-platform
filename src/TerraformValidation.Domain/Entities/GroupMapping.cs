namespace TerraformValidation.Domain.Entities;

public class GroupMapping
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string IdpGroupName { get; set; } = null!;
    public Guid TeamId { get; set; }
    public DateTime CreatedAt { get; set; }

    // Navigation
    public Team Team { get; set; } = null!;
}
