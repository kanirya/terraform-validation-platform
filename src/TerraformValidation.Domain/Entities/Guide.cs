namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A user-placed horizontal or vertical reference line on a Page, used for alignment and
/// snapping. Guides are per-Page. (figma-grade-canvas Requirements 21.1, 21.3, 25.1)
/// </summary>
public class Guide
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid PageId { get; set; }

    /// <summary>horizontal | vertical.</summary>
    public string Axis { get; set; } = null!;

    /// <summary>The guide's coordinate on the perpendicular axis, in logical units.</summary>
    public double Position { get; set; }

    public DateTime CreatedAt { get; set; }

    // Navigation
    public Page Page { get; set; } = null!;
}
