namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A per-Layer export configuration producing an output asset with a format, scale (or
/// absolute size), and filename suffix. (figma-grade-canvas Requirements 22.1, 22.2, 22.8)
/// </summary>
public class ExportSettingRow
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LayerId { get; set; }

    /// <summary>png | jpg | svg | pdf | webp.</summary>
    public string Format { get; set; } = null!;

    /// <summary>Output scale multiplier (e.g., 1, 2, 3). Ignored when an absolute size is used.</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>Filename suffix appended to the Layer name (e.g., "@2x"). May be empty.</summary>
    public string Suffix { get; set; } = "";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
