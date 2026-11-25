namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A named group of design Variables sharing a set of Modes (e.g., "Light"/"Dark").
/// (figma-grade-canvas Requirements 17.1, 17.2)
/// </summary>
public class VariableCollection
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>Ordered list of mode ids/names for this collection (JSON) (Req 17.2).</summary>
    public string ModesJson { get; set; } = "[]";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<DesignVariable> Variables { get; set; } = new();
}
