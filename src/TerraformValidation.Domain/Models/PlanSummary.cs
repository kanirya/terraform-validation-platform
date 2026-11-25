namespace TerraformValidation.Domain.Models;

public record PlanSummary(int TotalChanges, int Creates, int Updates, int Destroys);
