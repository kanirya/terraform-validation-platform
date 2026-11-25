namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A declared, overridable input on a design Component: boolean, text, instance-swap, or
/// variant. Extends the existing Studio <see cref="Component"/> with Figma-grade component
/// properties. (figma-grade-canvas Requirements 18.3, 18.4, 18.5, 18.6)
/// </summary>
public class ComponentPropertyDef
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ComponentId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>boolean | text | instance-swap | variant.</summary>
    public string Type { get; set; } = null!;

    /// <summary>Type-specific config: default value, bound nested layer/property, or variant values (JSON).</summary>
    public string ConfigJson { get; set; } = "{}";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public Component Component { get; set; } = null!;
}
