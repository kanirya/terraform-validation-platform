namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A named, independent Canvas within a Design. A Design contains one or more Pages,
/// each with its own Layers, Guides, and viewport. Styles, Variables, and Components are
/// shared across all Pages of the owning Design. (figma-grade-canvas Requirements 15.1, 15.6, 25.1)
/// </summary>
public class Page
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>Ordering of this Page within the Design's page list.</summary>
    public int Order { get; set; }

    /// <summary>Serialized per-Page viewport (pan/zoom) restored on page switch (Req 15.4).</summary>
    public string ViewportJson { get; set; } = "{}";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public InfraDesign Design { get; set; } = null!;
    public List<DesignLayer> Layers { get; set; } = new();
    public List<Guide> Guides { get; set; } = new();
}
