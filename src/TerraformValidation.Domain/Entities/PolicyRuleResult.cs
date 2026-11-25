namespace TerraformValidation.Domain.Entities;

public class PolicyRuleResult
{
    public Guid Id { get; set; }
    public Guid PolicyEvaluationId { get; set; }
    public Guid? PolicyRuleId { get; set; }
    public Guid PolicySetId { get; set; }
    public string PolicySetName { get; set; } = null!;
    public string RuleName { get; set; } = null!;
    public string ConditionType { get; set; } = null!;
    public string Severity { get; set; } = null!;
    public string Status { get; set; } = null!;
    public string? ViolationDetails { get; set; }

    // Navigation
    public PolicyEvaluation PolicyEvaluation { get; set; } = null!;
}
