namespace TerraformValidation.Domain.Entities;

public class SecurityEvent
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string EventType { get; set; } = null!; // login, logout, password_change, session_revoked, new_device, ip_change, failed_login, mfa_challenge
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? Details { get; set; }
    public string Severity { get; set; } = "info"; // info, warning, critical
    public DateTime Timestamp { get; set; }
}
