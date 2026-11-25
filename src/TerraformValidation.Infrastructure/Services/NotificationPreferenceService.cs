using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class NotificationPreferenceService : INotificationPreferenceService
{
    private static readonly string[] SupportedEventTypes =
    [
        "run:started", "run:completed", "run:failed",
        "apply:completed", "workspace:locked", "workspace:unlocked"
    ];

    private readonly PlatformDbContext _db;

    public NotificationPreferenceService(PlatformDbContext db) => _db = db;

    public async Task<Dictionary<string, bool>> GetPreferencesAsync(Guid userId, CancellationToken ct = default)
    {
        var existing = await _db.NotificationPreferences
            .Where(p => p.UserId == userId)
            .ToListAsync(ct);

        if (existing.Count == 0)
        {
            // Lazy initialization: create defaults for new users
            foreach (var eventType in SupportedEventTypes)
            {
                _db.NotificationPreferences.Add(new NotificationPreference
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    EventType = eventType,
                    Enabled = true
                });
            }
            await _db.SaveChangesAsync(ct);
            return SupportedEventTypes.ToDictionary(e => e, _ => true);
        }

        var result = new Dictionary<string, bool>();
        foreach (var eventType in SupportedEventTypes)
        {
            var pref = existing.FirstOrDefault(p => p.EventType == eventType);
            result[eventType] = pref?.Enabled ?? true;
        }
        return result;
    }

    public async Task UpdatePreferencesAsync(Guid userId, Dictionary<string, bool> preferences, CancellationToken ct = default)
    {
        var existing = await _db.NotificationPreferences
            .Where(p => p.UserId == userId)
            .ToListAsync(ct);

        foreach (var (eventType, enabled) in preferences)
        {
            var pref = existing.FirstOrDefault(p => p.EventType == eventType);
            if (pref is not null)
            {
                pref.Enabled = enabled;
            }
            else
            {
                _db.NotificationPreferences.Add(new NotificationPreference
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    EventType = eventType,
                    Enabled = enabled
                });
            }
        }

        await _db.SaveChangesAsync(ct);
    }
}
