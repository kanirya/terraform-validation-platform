using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A published, versioned collection of Components shared across a team or the
/// whole organization. (Requirements 11.7, 23.2)
/// </summary>
public class Library
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }

    /// <summary>Whether the library is scoped to a team or the entire organization.</summary>
    public LibraryScope Scope { get; set; } = LibraryScope.Team;

    /// <summary>The owning team when <see cref="Scope"/> is <see cref="LibraryScope.Team"/>.</summary>
    public Guid? TeamId { get; set; }

    public string Name { get; set; } = null!;

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<LibraryVersion> Versions { get; set; } = new();
}
