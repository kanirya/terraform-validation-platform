namespace TerraformValidation.Domain.Entities;

public class UserSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string SessionToken { get; set; } = null!; // SHA256 hash of the cookie value
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime LastActivityAt { get; set; }
    public bool IsRevoked { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? CsrfToken { get; set; } // Anti-CSRF token bound to session
    public string? DeviceFingerprint { get; set; } // SHA256(UserAgent + Accept-Language + Screen)
    public string? GeoLocation { get; set; } // Approximate location from IP
    public bool IsTrustedDevice { get; set; }

    // Navigation
    public AppUser User { get; set; } = null!;
}
