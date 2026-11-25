using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

public class AuthAuditLogger
{
    private readonly PlatformDbContext _db;
    public AuthAuditLogger(PlatformDbContext db) => _db = db;

    public async Task LogAsync(string eventType, Guid? userId, string? ipAddress, bool success, string? details = null, CancellationToken ct = default)
    {
        _db.AuthAuditEntries.Add(new AuthAuditEntry
        {
            Id = Guid.NewGuid(),
            EventType = eventType,
            UserId = userId,
            IpAddress = ipAddress,
            Timestamp = DateTime.UtcNow,
            Success = success,
            Details = details
        });
        await _db.SaveChangesAsync(ct);
    }
}
