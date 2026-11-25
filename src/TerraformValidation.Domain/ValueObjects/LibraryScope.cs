namespace TerraformValidation.Domain.ValueObjects;

/// <summary>
/// Visibility scope of a published component <see cref="Entities.Library"/>.
/// (Requirement 11.7)
/// </summary>
public enum LibraryScope
{
    Team,
    Organization
}
