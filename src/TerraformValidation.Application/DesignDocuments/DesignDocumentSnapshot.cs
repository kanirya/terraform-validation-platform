namespace TerraformValidation.Application.DesignDocuments;

/// <summary>
/// A serializable snapshot of a complete design document for the Figma-grade
/// canvas: pages (with their layers and guides) plus the document-shared styles,
/// variables, components, and interactions. Used by the persistence layer to
/// serialize/deserialize a design losslessly. (figma-grade-canvas Requirements 25.1, 25.2)
/// </summary>
public sealed class DesignDocumentSnapshot
{
    public Guid DesignId { get; set; }
    public Guid OrganizationId { get; set; }
    public List<PageSnapshot> Pages { get; set; } = new();
    public List<StyleSnapshot> Styles { get; set; } = new();
    public List<VariableCollectionSnapshot> VariableCollections { get; set; } = new();
    public List<ComponentSnapshot> Components { get; set; } = new();
    public List<InteractionSnapshot> Interactions { get; set; } = new();
}

public sealed class PageSnapshot
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public int Order { get; set; }
    public string ViewportJson { get; set; } = "{}";
    public List<LayerSnapshot> Layers { get; set; } = new();
    public List<GuideSnapshot> Guides { get; set; } = new();
}

/// <summary>A layer of any kind with all serialized properties (Req 25.2).</summary>
public sealed class LayerSnapshot
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid? ParentId { get; set; }
    public int Order { get; set; }
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public bool IsMask { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double Rotation { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    public double Opacity { get; set; } = 1.0;
    public string BlendMode { get; set; } = "normal";
    public string? CornerRadiiJson { get; set; }
    public string FillsJson { get; set; } = "[]";
    public string StrokesJson { get; set; } = "[]";
    public string EffectsJson { get; set; } = "[]";
    public string? ConstraintsJson { get; set; }
    public string? AutoLayoutJson { get; set; }
    public string DataJson { get; set; } = "{}";
    public string? ExportSettingsJson { get; set; }
    public Guid? ResourceNodeId { get; set; }
}

public sealed class GuideSnapshot
{
    public Guid Id { get; set; }
    public string Axis { get; set; } = "";
    public double Position { get; set; }
}

public sealed class StyleSnapshot
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string DefinitionJson { get; set; } = "{}";
}

public sealed class VariableCollectionSnapshot
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string ModesJson { get; set; } = "[]";
    public List<VariableSnapshot> Variables { get; set; } = new();
}

public sealed class VariableSnapshot
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string ValuesJson { get; set; } = "{}";
    public string ScopesJson { get; set; } = "[]";
}

public sealed class ComponentSnapshot
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public List<ComponentPropertySnapshot> Properties { get; set; } = new();
}

public sealed class ComponentPropertySnapshot
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string ConfigJson { get; set; } = "{}";
}

public sealed class InteractionSnapshot
{
    public Guid Id { get; set; }
    public Guid SourceLayerId { get; set; }
    public string TriggerJson { get; set; } = "{}";
    public string ActionsJson { get; set; } = "[]";
}
