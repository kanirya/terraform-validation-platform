using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

public class SecurityEventService : ISecurityEventService
{
    private readonly PlatformDbContext _db;

    public SecurityEventService(PlatformDbContext db) => _db = db;

    public async Task LogEventAsync(Guid userId, string eventType, string? ipAddress, string? userAgent, string? details = null, string severity = "info", CancellationToken ct = default)
    {
        _db.SecurityEvents.Add(new SecurityEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            EventType = eventType,
            IpAddress = ipAddress,
            UserAgent = userAgent,
            Details = details,
            Severity = severity,
            Timestamp = DateTime.UtcNow
        });
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<SecurityEvent>> GetRecentEventsAsync(Guid userId, int count = 50, CancellationToken ct = default)
    {
        return await _db.SecurityEvents
            .Where(e => e.UserId == userId)
            .OrderByDescending(e => e.Timestamp)
            .Take(count)
            .ToListAsync(ct);
    }

    public async Task<bool> IsNewDeviceAsync(Guid userId, string? deviceFingerprint, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(deviceFingerprint)) return true;
        return !await _db.Set<UserSession>()
            .AnyAsync(s => s.UserId == userId && s.DeviceFingerprint == deviceFingerprint, ct);
    }

    public async Task<bool> IsNewIpAsync(Guid userId, string? ipAddress, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ipAddress)) return true;
        return !await _db.Set<UserSession>()
            .AnyAsync(s => s.UserId == userId && s.IpAddress == ipAddress, ct);
    }
}
