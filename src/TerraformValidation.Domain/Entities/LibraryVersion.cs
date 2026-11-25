namespace TerraformValidation.Domain.Entities;

/// <summary>
/// An immutable, versioned entry published to a <see cref="Library"/>, capturing a
/// full snapshot of a component at publish time. Consuming designs pin to a specific
/// version and may update to newer ones. (Requirements 11.7, 11.8, 25.1)
/// </summary>
public class LibraryVersion
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LibraryId { get; set; }
    public Guid ComponentId { get; set; }

    /// <summary>Semantic version string of this published entry.</summary>
    public string SemVer { get; set; } = null!;

    /// <summary>Full component snapshot (nodes + edges + config) captured at publish time.</summary>
    public string SnapshotJson { get; set; } = "{}";

    public DateTime PublishedAt { get; set; }
    public Guid PublishedBy { get; set; }

    // Navigation
    public Library Library { get; set; } = null!;
}
