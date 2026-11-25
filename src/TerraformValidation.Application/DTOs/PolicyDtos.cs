namespace TerraformValidation.Application.DTOs;

public record PolicyResult(bool Compliant, List<PolicyViolation> Violations, int EvaluatedRules);

public record PolicyViolation(string RuleName, string Resource, string Description, string Severity);
