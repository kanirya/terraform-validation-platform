namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A named, divergent line of a Design's history that can be edited independently and
/// merged. Initialized from a source version; the head version tracks the branch's
/// current state. (Requirements 15.1, 15.2, 23.2)
/// </summary>
public class DesignBranch
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    public string Name { get; set; } = null!;

    /// <summary>The version the branch was created from.</summary>
    public Guid SourceVersionId { get; set; }

    /// <summary>The most recent version recorded on this branch.</summary>
    public Guid HeadVersionId { get; set; }

    public DateTime CreatedAt { get; set; }
}
