namespace TerraformValidation.Domain.Models;

public record CostEstimateData(
    decimal TotalMonthlyCost,
    decimal TotalMonthlyDelta,
    List<ResourceCostData> Resources,
    bool CostSpikeDetected,
    string Currency);
