namespace TerraformValidation.Application.Interfaces;

public interface ISecurityEventService
{
    Task LogEventAsync(Guid userId, string eventType, string? ipAddress, string? userAgent, string? details = null, string severity = "info", CancellationToken ct = default);
    Task<List<TerraformValidation.Domain.Entities.SecurityEvent>> GetRecentEventsAsync(Guid userId, int count = 50, CancellationToken ct = default);
    Task<bool> IsNewDeviceAsync(Guid userId, string? deviceFingerprint, CancellationToken ct = default);
    Task<bool> IsNewIpAsync(Guid userId, string? ipAddress, CancellationToken ct = default);
}
