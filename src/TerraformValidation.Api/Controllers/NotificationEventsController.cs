using System.Security.Claims;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StackExchange.Redis;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/notifications")]
public class NotificationEventsController : ControllerBase
{
    private readonly IConnectionMultiplexer _redis;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public NotificationEventsController(IConnectionMultiplexer redis)
    {
        _redis = redis;
    }

    [HttpGet("stream")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task GetNotificationStream(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null)
        {
            Response.StatusCode = 401;
            return;
        }

        Response.Headers["Content-Type"] = "text/event-stream";
        Response.Headers["Cache-Control"] = "no-cache";
        Response.Headers["Connection"] = "keep-alive";

        var subscriber = _redis.GetSubscriber();
        var channel = RedisChannel.Literal($"notifications:{userId}");
        var bridge = Channel.CreateUnbounded<string>();

        await subscriber.SubscribeAsync(channel, (_, message) =>
        {
            if (!message.IsNullOrEmpty)
                bridge.Writer.TryWrite((string)message!);
        });

        try
        {
            await foreach (var message in bridge.Reader.ReadAllAsync(ct))
            {
                await Response.WriteAsync($"data: {message}\n\n", ct);
                await Response.Body.FlushAsync(ct);
            }
        }
        finally
        {
            await subscriber.UnsubscribeAsync(channel);
            bridge.Writer.TryComplete();
        }
    }

    private Guid? GetUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}
