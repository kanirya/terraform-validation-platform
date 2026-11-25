namespace TerraformValidation.Domain.Entities;

public class VariableSetWorkspace
{
    public Guid VariableSetId { get; set; }
    public Guid WorkspaceId { get; set; }

    // Navigation
    public VariableSet VariableSet { get; set; } = null!;
}
