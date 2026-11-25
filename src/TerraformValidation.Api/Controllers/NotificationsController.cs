using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/notifications")]
public class NotificationsController : ControllerBase
{
    private readonly INotificationService _notificationService;

    public NotificationsController(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> ListNotifications(
        [FromQuery] int limit = 20,
        [FromQuery] bool unreadOnly = false,
        CancellationToken ct = default)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var notifications = await _notificationService.GetNotificationsAsync(userId.Value, limit, unreadOnly, ct);
        return Ok(notifications);
    }

    [HttpGet("unread-count")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetUnreadCount(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var count = await _notificationService.GetUnreadCountAsync(userId.Value, ct);
        return Ok(new { count });
    }

    [HttpPut("{id:guid}/read")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> MarkAsRead(Guid id, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        await _notificationService.MarkAsReadAsync(id, userId.Value, ct);
        return NoContent();
    }

    [HttpPut("read-all")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> MarkAllAsRead(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        await _notificationService.MarkAllAsReadAsync(userId.Value, ct);
        return NoContent();
    }

    private Guid? GetUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}
