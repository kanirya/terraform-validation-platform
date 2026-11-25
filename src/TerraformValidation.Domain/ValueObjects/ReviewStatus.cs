namespace TerraformValidation.Domain.ValueObjects;

/// <summary>
/// Review state of a Design as it moves through the approval flow.
/// (Requirements 13.6–13.8)
/// </summary>
public enum ReviewStatus
{
    None,
    InReview,
    Approved,
    ChangesRequested
}
