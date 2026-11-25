using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Grants a user a role on a Design. Roles follow the capability lattice
/// Viewer &lt; Commenter &lt; Editor &lt; Admin. (Requirements 21.3–21.7, 23.2)
/// </summary>
public class DesignCollaborator
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    public Guid UserId { get; set; }
    public DesignRole Role { get; set; } = DesignRole.Viewer;

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
