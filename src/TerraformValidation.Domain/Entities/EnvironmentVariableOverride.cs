namespace TerraformValidation.Domain.Entities;

public class EnvironmentVariableOverride
{
    public Guid Id { get; set; }
    public Guid WorkspaceVariableId { get; set; }
    public string EnvironmentTier { get; set; } = null!;
    public string Value { get; set; } = null!;
    public bool IsSensitive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public WorkspaceVariable WorkspaceVariable { get; set; } = null!;
}
