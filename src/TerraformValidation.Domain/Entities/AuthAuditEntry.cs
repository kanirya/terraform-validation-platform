namespace TerraformValidation.Domain.Entities;

public class AuthAuditEntry
{
    public Guid Id { get; set; }
    public string EventType { get; set; } = null!; // "login", "logout", "login_failed", "token_refresh", "permission_denied", "org_created"
    public Guid? UserId { get; set; }
    public string? IpAddress { get; set; }
    public DateTime Timestamp { get; set; }
    public bool Success { get; set; }
    public string? Details { get; set; }
}
