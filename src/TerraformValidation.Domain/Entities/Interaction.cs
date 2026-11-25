namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A prototype behavior on a Layer: a Trigger paired with one or more Actions
/// (navigate, back, open/close/swap overlay, scroll-to, open-link, set-variable, conditional).
/// (figma-grade-canvas Requirements 19.1, 19.2, 19.3, 19.4)
/// </summary>
public class Interaction
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    /// <summary>The Layer that owns this Interaction.</summary>
    public Guid SourceLayerId { get; set; }

    /// <summary>Trigger definition: kind plus parameters (delay, key, etc.) (JSON).</summary>
    public string TriggerJson { get; set; } = "{}";

    /// <summary>Ordered Actions with animation/easing/duration (JSON).</summary>
    public string ActionsJson { get; set; } = "[]";

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
