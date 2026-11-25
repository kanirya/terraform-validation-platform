namespace TerraformValidation.Domain.Models;

public record ResourceCostData(string ResourceName, decimal MonthlyCost, decimal MonthlyDelta, string Unit);
