namespace TerraformValidation.Domain.Entities;

public class PolicySetWorkspace
{
    public Guid PolicySetId { get; set; }
    public Guid WorkspaceId { get; set; }

    // Navigation
    public PolicySet PolicySet { get; set; } = null!;
}
