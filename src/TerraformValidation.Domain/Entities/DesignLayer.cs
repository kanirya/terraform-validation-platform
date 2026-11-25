namespace TerraformValidation.Domain.Entities;

/// <summary>
/// The unified base object of the design canvas. Every object — shapes, vectors, text,
/// images, frames, groups, sections, connectors, stickies, and infrastructure resource
/// nodes — is a Layer in an ordered, nestable tree. Terraform generation reads only the
/// <c>resource</c> kind (linked to a <see cref="DesignNode"/> via <see cref="ResourceNodeId"/>).
/// (figma-grade-canvas Requirements 1.1, 25.1, 25.2, 25.7, 26.1)
/// </summary>
public class DesignLayer
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }
    public Guid PageId { get; set; }

    /// <summary>frame | group | section | rectangle | ellipse | line | polygon | star | vector | text | image | connector | sticky | resource.</summary>
    public string Kind { get; set; } = null!;
    public string Name { get; set; } = null!;

    /// <summary>Parent Layer id; null for a Page root. Must never form a cycle (Req 25.7).</summary>
    public Guid? ParentId { get; set; }

    /// <summary>Z-order index among siblings.</summary>
    public int Order { get; set; }

    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public bool IsMask { get; set; }

    // Geometry (top-left origin; rotation in degrees).
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double Rotation { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }

    // Appearance.
    public double Opacity { get; set; } = 1.0;
    public string BlendMode { get; set; } = "normal";
    public string? CornerRadiiJson { get; set; }
    public double? CornerSmoothing { get; set; }

    /// <summary>Ordered fill Paints (JSON).</summary>
    public string FillsJson { get; set; } = "[]";

    /// <summary>Ordered stroke Paints (JSON).</summary>
    public string StrokesJson { get; set; } = "[]";

    /// <summary>Ordered Effects (JSON).</summary>
    public string EffectsJson { get; set; } = "[]";

    public string? ConstraintsJson { get; set; }
    public string? AutoLayoutJson { get; set; }
    public string? LayoutGridsJson { get; set; }

    /// <summary>Frames only: whether descendants are clipped to the frame bounds (Req 9.2).</summary>
    public bool? ClipContent { get; set; }

    /// <summary>property -> styleId bindings (JSON) (Req 16.2).</summary>
    public string? StyleBindingsJson { get; set; }

    /// <summary>property -> variableId bindings (JSON) (Req 17.3).</summary>
    public string? VariableBindingsJson { get; set; }

    /// <summary>Kind-specific data (vector network / text runs / image ref / resource config / connector) (JSON).</summary>
    public string DataJson { get; set; } = "{}";

    /// <summary>Per-Layer export settings (JSON) (Req 22.1).</summary>
    public string? ExportSettingsJson { get; set; }

    /// <summary>When Kind == "resource", links to the generation source of truth (Req 26.1).</summary>
    public Guid? ResourceNodeId { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public Page Page { get; set; } = null!;
}
