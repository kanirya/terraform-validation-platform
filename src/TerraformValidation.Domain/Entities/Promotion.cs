namespace TerraformValidation.Domain.Entities;

public class Promotion
{
    public Guid Id { get; set; }
    public Guid SourceRunId { get; set; }
    public Guid? TargetRunId { get; set; }
    public Guid SourceWorkspaceId { get; set; }
    public Guid TargetWorkspaceId { get; set; }
    public string SourceEnvironment { get; set; } = null!;
    public string TargetEnvironment { get; set; } = null!;
    public string Status { get; set; } = "pending";
    public Guid InitiatedBy { get; set; }
    public DateTime CreatedAt { get; set; }

    // Navigation
    public List<PromotionApproval> Approvals { get; set; } = new();
}
