namespace TerraformValidation.Application.DTOs;

public record CostEstimate(
    decimal TotalMonthlyCost,
    decimal TotalMonthlyDelta,
    List<ResourceCost> Resources,
    bool CostSpikeDetected,
    string Currency);

public record ResourceCost(string ResourceName, decimal MonthlyCost, decimal MonthlyDelta, string Unit);
