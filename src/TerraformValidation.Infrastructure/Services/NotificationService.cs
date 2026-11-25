using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class NotificationService : INotificationService
{
    private readonly PlatformDbContext _db;
    private readonly INotificationPreferenceService _preferenceService;
    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<NotificationService> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public NotificationService(
        PlatformDbContext db,
        INotificationPreferenceService preferenceService,
        IConnectionMultiplexer redis,
        ILogger<NotificationService> logger)
    {
        _db = db;
        _preferenceService = preferenceService;
        _redis = redis;
        _logger = logger;
    }

    public async Task CreateNotificationsForEventAsync(NotificationEvent evt, CancellationToken ct = default)
    {
        try
        {
            // Resolve users with access to the workspace
            var userIds = await ResolveWorkspaceUsersAsync(evt.WorkspaceId, evt.OrganizationId, ct);

            if (userIds.Count == 0)
                return;

            var notifications = new List<Notification>();
            var subscriber = _redis.GetSubscriber();

            foreach (var userId in userIds)
            {
                try
                {
                    // Check user preferences
                    var prefs = await _preferenceService.GetPreferencesAsync(userId, ct);
                    if (prefs.TryGetValue(evt.EventType, out var enabled) && !enabled)
                        continue;

                    var notification = new Notification
                    {
                        Id = Guid.NewGuid(),
                        UserId = userId,
                        EventType = evt.EventType,
                        Title = evt.Title,
                        Message = evt.Message,
                        ResourceType = evt.ResourceType,
                        ResourceId = evt.ResourceId,
                        WorkspaceId = evt.WorkspaceId,
                        IsRead = false,
                        CreatedAt = DateTime.UtcNow
                    };
                    notifications.Add(notification);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to create notification for user {UserId}", userId);
                }
            }

            if (notifications.Count > 0)
            {
                _db.Notifications.AddRange(notifications);
                await _db.SaveChangesAsync(ct);

                // Publish to Redis for SSE delivery
                foreach (var n in notifications)
                {
                    try
                    {
                        var channel = RedisChannel.Literal($"notifications:{n.UserId}");
                        var json = JsonSerializer.Serialize(n, JsonOptions);
                        await subscriber.PublishAsync(channel, json);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to publish notification to Redis for user {UserId}", n.UserId);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create notifications for event {EventType}", evt.EventType);
        }
    }

    public async Task<List<Notification>> GetNotificationsAsync(Guid userId, int limit = 20, bool unreadOnly = false, CancellationToken ct = default)
    {
        var query = _db.Notifications.Where(n => n.UserId == userId);
        if (unreadOnly)
            query = query.Where(n => !n.IsRead);
        return await query
            .OrderByDescending(n => n.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default)
    {
        return await _db.Notifications
            .CountAsync(n => n.UserId == userId && !n.IsRead, ct);
    }

    public async Task MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default)
    {
        var notification = await _db.Notifications
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.UserId == userId, ct);
        if (notification is not null)
        {
            notification.IsRead = true;
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default)
    {
        await _db.Notifications
            .Where(n => n.UserId == userId && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true), ct);
    }

    private async Task<List<Guid>> ResolveWorkspaceUsersAsync(Guid? workspaceId, Guid? organizationId, CancellationToken ct)
    {
        var userIds = new HashSet<Guid>();

        if (workspaceId.HasValue)
        {
            // Get users who have team-based workspace access
            var teamUserIds = await (
                from twa in _db.TeamWorkspaceAccess
                join tm in _db.TeamMembers on twa.TeamId equals tm.TeamId
                where twa.WorkspaceId == workspaceId.Value
                select tm.UserId
            ).Distinct().ToListAsync(ct);

            foreach (var id in teamUserIds)
                userIds.Add(id);
        }

        if (organizationId.HasValue)
        {
            // Org admins get notifications for all workspaces
            var adminIds = await _db.OrganizationMembers
                .Where(m => m.OrganizationId == organizationId.Value && m.Role == "admin")
                .Select(m => m.UserId)
                .ToListAsync(ct);

            foreach (var id in adminIds)
                userIds.Add(id);
        }

        return userIds.ToList();
    }
}
