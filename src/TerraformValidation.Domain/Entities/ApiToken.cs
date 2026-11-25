namespace TerraformValidation.Domain.Entities;

/// <summary>
/// API token for machine access (CI/CD, automation).
/// Can be scoped to user, organization, or workspace level.
/// </summary>
public class ApiToken
{
    public Guid Id { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid? OrganizationId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public string Name { get; set; } = null!; // e.g. "CI/CD Pipeline Token"
    public string TokenHash { get; set; } = null!; // SHA256 hash of the token
    public string TokenPrefix { get; set; } = null!; // First 8 chars for identification, e.g. "tfp_abc1"
    public string Scope { get; set; } = "read"; // "read", "write", "admin"
    public string TokenType { get; set; } = "user"; // "user", "organization", "workspace"
    public DateTime? ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public bool IsRevoked { get; set; }
    public DateTime? RevokedAt { get; set; }

    // Navigation
    public AppUser CreatedBy { get; set; } = null!;
}
