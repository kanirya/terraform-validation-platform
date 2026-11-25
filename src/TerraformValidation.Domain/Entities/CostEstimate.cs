namespace TerraformValidation.Domain.Entities;

public class CostEstimate
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public decimal TotalMonthlyCost { get; set; }
    public decimal? PreviousMonthlyCost { get; set; }
    public decimal? DeltaMonthlyCost { get; set; }
    public string Status { get; set; } = "available"; // available, unavailable
    public string? UnavailableReason { get; set; }
    public DateTime CreatedAt { get; set; }

    // Navigation
    public List<ResourceCostItem> Resources { get; set; } = new();
}

public class ResourceCostItem
{
    public Guid Id { get; set; }
    public Guid CostEstimateId { get; set; }
    public string Address { get; set; } = null!;
    public string ResourceType { get; set; } = null!;
    public decimal MonthlyCost { get; set; }
    public decimal? PreviousCost { get; set; }
    public string DeltaType { get; set; } = null!; // create, destroy, modify, no-change

    // Navigation
    public CostEstimate CostEstimate { get; set; } = null!;
}
