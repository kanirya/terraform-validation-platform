namespace TerraformValidation.Domain.Entities;

public class PolicyEvaluation
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public string OverallStatus { get; set; } = null!;
    public DateTime EvaluatedAt { get; set; }
    public string? OverrideBy { get; set; }
    public DateTime? OverrideAt { get; set; }

    // Navigation
    public List<PolicyRuleResult> RuleResults { get; set; } = new();
}
