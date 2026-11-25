using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Entities;

public class PolicySet
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public bool IsEnabled { get; set; } = true;
    public PolicyScopeType ScopeType { get; set; } = PolicyScopeType.Organization;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<PolicyRule> Rules { get; set; } = new();
    public List<PolicySetWorkspace> WorkspaceAssignments { get; set; } = new();
}
