namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A placed occurrence of a <see cref="Component"/> on a Design's Canvas. The
/// instance stores only sparse <see cref="OverridesJson"/> — property values that
/// differ from the component definition — so definition updates propagate to
/// non-overridden properties. (Requirements 11.2, 11.3, 11.4, 23.2)
/// </summary>
public class ComponentInstance
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }
    public Guid ComponentId { get; set; }

    /// <summary>The pinned library version this instance resolves against, if placed from a library.</summary>
    public Guid? LibraryVersionId { get; set; }

    /// <summary>Sparse per-instance overrides; only properties that differ from the definition.</summary>
    public string OverridesJson { get; set; } = "{}";

    /// <summary>The selected <see cref="ComponentVariant"/> name, if any.</summary>
    public string? SelectedVariant { get; set; }

    public double PositionX { get; set; }
    public double PositionY { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
