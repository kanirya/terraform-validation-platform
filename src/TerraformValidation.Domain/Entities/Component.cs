namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A reusable, named design unit (analogous to a Figma component) that can be
/// instantiated multiple times. The definition captures the source nodes, edges,
/// and configuration as a JSON template. (Requirements 11.1, 11.2, 23.2)
/// </summary>
public class Component
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }

    /// <summary>The Design the component was created from, if any.</summary>
    public Guid? SourceDesignId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>Nodes + edges + configuration template captured for this component.</summary>
    public string DefinitionJson { get; set; } = "{}";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<ComponentVariant> Variants { get; set; } = new();
}
