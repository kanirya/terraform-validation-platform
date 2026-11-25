namespace TerraformValidation.Domain.Entities;

public class VariableSetVariable
{
    public Guid Id { get; set; }
    public Guid VariableSetId { get; set; }
    public string Key { get; set; } = null!;
    public string Value { get; set; } = null!;
    public string? Description { get; set; }
    public string Category { get; set; } = "environment"; // "terraform" or "environment"
    public bool Sensitive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public VariableSet VariableSet { get; set; } = null!;
}
