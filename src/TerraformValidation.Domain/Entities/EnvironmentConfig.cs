namespace TerraformValidation.Domain.Entities;

public class EnvironmentConfig
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public int DevAutoCleanupDays { get; set; } = 30;
    public int StagingRequiredApprovers { get; set; } = 1;
    public int ProductionRequiredApprovers { get; set; } = 2;
    public DateTime UpdatedAt { get; set; }
}
