using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Entities;

/// <summary>
/// The review state of a Design as it moves through the approval flow, tracking the
/// requested reviewers and their approvals. (Requirements 13.6, 13.7, 13.8, 23.2)
/// </summary>
public class ReviewState
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    public ReviewStatus Status { get; set; } = ReviewStatus.None;

    /// <summary>Users whose approval is requested for the current review.</summary>
    public List<Guid> RequestedReviewers { get; set; } = new();

    /// <summary>Reviewers who have approved the current review.</summary>
    public List<Guid> Approvals { get; set; } = new();

    /// <summary>The reviewer who requested changes, when <see cref="Status"/> is ChangesRequested.</summary>
    public Guid? ChangesRequestedBy { get; set; }

    public DateTime UpdatedAt { get; set; }
}
