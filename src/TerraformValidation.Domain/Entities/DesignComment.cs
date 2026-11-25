namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A comment thread anchored to a Node or a Canvas region. Threads carry chronological
/// replies and can be resolved/reopened. (Requirements 13.1, 13.2, 13.4, 13.5, 23.2)
/// </summary>
public class DesignComment
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    /// <summary>The anchored Node, when the thread is pinned to a specific node.</summary>
    public Guid? AnchorNodeId { get; set; }

    /// <summary>Canvas-region anchor coordinates, when the thread is pinned to a region.</summary>
    public double? AnchorX { get; set; }
    public double? AnchorY { get; set; }

    public Guid AuthorId { get; set; }
    public string Body { get; set; } = null!;
    public bool Resolved { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<CommentReply> Replies { get; set; } = new();
}
