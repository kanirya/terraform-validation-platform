namespace TerraformValidation.Domain.Entities;

public class WorkspaceVariable
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Key { get; set; } = null!;
    public string Value { get; set; } = null!;
    public string? Description { get; set; }
    /// <summary>"terraform" or "environment"</summary>
    public string Category { get; set; } = "environment";
    public bool Sensitive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
