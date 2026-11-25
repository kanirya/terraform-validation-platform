namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Metadata for a binary asset (image or font) placed on the canvas. The binary content
/// lives in org-scoped object storage keyed by <see cref="BlobKey"/>; this row stores only
/// metadata and a content hash for de-duplication. (figma-grade-canvas Requirements 14.7, 27.7)
/// </summary>
public class Asset
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }

    /// <summary>image | font.</summary>
    public string Kind { get; set; } = null!;

    /// <summary>Object-storage key for the binary content (org-scoped).</summary>
    public string BlobKey { get; set; } = null!;

    public string ContentType { get; set; } = null!;
    public long Bytes { get; set; }

    /// <summary>SHA-256 of the content, used for de-duplication (Req 14.7).</summary>
    public string Sha256 { get; set; } = null!;

    public DateTime CreatedAt { get; set; }
}
