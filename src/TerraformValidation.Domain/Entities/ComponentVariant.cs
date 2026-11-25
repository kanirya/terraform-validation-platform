namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A named alternative configuration of a <see cref="Component"/> (e.g. "public
/// subnet" vs "private subnet") that an Instance can switch among. (Requirement 11.6)
/// </summary>
public class ComponentVariant
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ComponentId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>Configuration overrides that define this variant relative to the component definition.</summary>
    public string ConfigJson { get; set; } = "{}";

    // Navigation
    public Component Component { get; set; } = null!;
}
