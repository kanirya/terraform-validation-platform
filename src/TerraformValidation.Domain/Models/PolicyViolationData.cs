namespace TerraformValidation.Domain.Models;

public record PolicyViolationData(string RuleName, string Resource, string Description, string Severity);
