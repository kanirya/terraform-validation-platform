namespace TerraformValidation.Domain.Entities;

public class PromotionApproval
{
    public Guid Id { get; set; }
    public Guid PromotionId { get; set; }
    public Guid ReviewerId { get; set; }
    public string Decision { get; set; } = null!; // approved, rejected
    public string? Reason { get; set; }
    public DateTime Timestamp { get; set; }

    // Navigation
    public Promotion Promotion { get; set; } = null!;
}
