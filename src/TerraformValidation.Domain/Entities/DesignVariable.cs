namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A named, typed value resolvable per Mode and aliasable to other Variables. A color
/// Variable bound to a resource Layer is presentation-only and is never emitted into
/// generated Terraform. (figma-grade-canvas Requirements 17.1, 17.2, 17.4, 17.7, 17.8)
/// </summary>
public class DesignVariable
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CollectionId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>color | number | string | boolean.</summary>
    public string Type { get; set; } = null!;

    /// <summary>modeId -> concrete value or alias reference (JSON) (Req 17.2, 17.4).</summary>
    public string ValuesJson { get; set; } = "{}";

    /// <summary>Property categories this Variable may bind to (JSON) (Req 17.7).</summary>
    public string ScopesJson { get; set; } = "[]";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public VariableCollection Collection { get; set; } = null!;
}
