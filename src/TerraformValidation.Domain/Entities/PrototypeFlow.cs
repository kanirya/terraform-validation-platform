namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A named prototype path beginning at a Starting Point Frame, optionally presented within
/// a device frame. (figma-grade-canvas Requirements 19.6, 20.3)
/// </summary>
public class PrototypeFlow
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>The Frame Layer id where this Flow begins (Req 19.6).</summary>
    public Guid StartFrameId { get; set; }

    /// <summary>Optional device-frame descriptor for Present Mode (JSON) (Req 20.3).</summary>
    public string? DeviceJson { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
