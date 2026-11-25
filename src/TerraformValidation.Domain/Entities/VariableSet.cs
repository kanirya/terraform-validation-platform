namespace TerraformValidation.Domain.Entities;

public class VariableSet
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public string Scope { get; set; } = "workspace-specific"; // "global" or "workspace-specific"
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<VariableSetVariable> Variables { get; set; } = new();
    public List<VariableSetWorkspace> WorkspaceAssignments { get; set; } = new();
}
