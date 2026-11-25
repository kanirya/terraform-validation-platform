using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Entities;

public class PolicyRule
{
    public Guid Id { get; set; }
    public Guid PolicySetId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public PolicySeverity Severity { get; set; }
    public string ConditionType { get; set; } = null!;
    public string ConditionParams { get; set; } = "{}";
    public int SortOrder { get; set; }

    // Navigation
    public PolicySet PolicySet { get; set; } = null!;
}
