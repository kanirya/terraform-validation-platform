namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A named or autosaved snapshot of a Design at a point in time. The snapshot stores
/// the full nodes + edges + canvas state so that restoring a version reproduces the
/// design exactly (fidelity). (Requirements 14.2–14.6, 23.2)
/// </summary>
public class DesignVersion
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    /// <summary>The branch this version belongs to, or null for the main line.</summary>
    public Guid? BranchId { get; set; }

    /// <summary>User-provided label for named versions; null for plain autosaves.</summary>
    public string? Label { get; set; }

    /// <summary>True when this version was recorded by autosave rather than a manual/named save.</summary>
    public bool IsAutosave { get; set; }

    /// <summary>Full nodes + edges + canvas state captured at this version.</summary>
    public string SnapshotJson { get; set; } = "{}";

    public Guid CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}
