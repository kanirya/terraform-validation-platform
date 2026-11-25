using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface INotificationService
{
    Task CreateNotificationsForEventAsync(NotificationEvent evt, CancellationToken ct = default);
    Task<List<Notification>> GetNotificationsAsync(Guid userId, int limit = 20, bool unreadOnly = false, CancellationToken ct = default);
    Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default);
    Task MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default);
    Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default);
}
