namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A reply appended to a <see cref="DesignComment"/> thread in chronological order.
/// (Requirement 13.2)
/// </summary>
public class CommentReply
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CommentId { get; set; }

    public Guid AuthorId { get; set; }
    public string Body { get; set; } = null!;

    public DateTime CreatedAt { get; set; }

    // Navigation
    public DesignComment Comment { get; set; } = null!;
}
