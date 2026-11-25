namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A named, reusable set of properties bound to Layers: color, text, effect, or grid style.
/// Editing a Style updates every bound, non-overridden Layer. Styles are Design-scoped and
/// may be published to a Library. (figma-grade-canvas Requirements 16.1, 16.3, 16.6, 16.7)
/// </summary>
public class DesignStyle
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    /// <summary>color | text | effect | grid.</summary>
    public string Kind { get; set; } = null!;

    /// <summary>Style name; "/"-separated segments organize styles into groups (Req 16.6).</summary>
    public string Name { get; set; } = null!;

    /// <summary>The captured property values for this Style (JSON).</summary>
    public string DefinitionJson { get; set; } = "{}";

    /// <summary>Set when the Style has been published to a Library (Req 16.7).</summary>
    public Guid? LibraryVersionId { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
