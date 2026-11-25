using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A URL token granting scoped access to a Design, optionally to unauthenticated
/// recipients. The token is unguessable; access can be revoked or expire.
/// (Requirements 21.8–21.11, 27.3, 27.4)
/// </summary>
public class ShareLink
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DesignId { get; set; }

    /// <summary>Unguessable link token.</summary>
    public string Token { get; set; } = null!;

    /// <summary>Role granted to recipients who open the link.</summary>
    public DesignRole Role { get; set; } = DesignRole.Viewer;

    /// <summary>When true, unauthenticated recipients may view the design read-only.</summary>
    public bool PublicReadOnly { get; set; }

    /// <summary>Optional expiry after which the link is denied.</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>When true, access through this link is immediately denied.</summary>
    public bool Revoked { get; set; }

    public Guid CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}
