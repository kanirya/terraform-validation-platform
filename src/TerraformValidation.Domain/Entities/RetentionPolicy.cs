namespace TerraformValidation.Domain.Entities;

public class RetentionPolicy
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public int RetentionDays { get; set; } = 90; // 30, 60, 90, 180, 365, -1 (indefinite)
    public DateTime UpdatedAt { get; set; }
}
