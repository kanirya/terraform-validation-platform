using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using StackExchange.Redis;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Redis;

public class RedisEventPublisher : IEventPublisher
{
    private readonly IConnectionMultiplexer _redis;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public RedisEventPublisher(IConnectionMultiplexer redis)
    {
        _redis = redis;
    }

    public async Task PublishRunStatusAsync(Guid runId, PipelineStage stage, RunStatus status, CancellationToken ct = default)
    {
        var subscriber = _redis.GetSubscriber();
        var channel = RedisChannel.Literal($"run:{runId}");
        var evt = new RunStatusEvent(runId, stage, status, DateTime.UtcNow);
        var json = JsonSerializer.Serialize(evt, JsonOptions);
        await subscriber.PublishAsync(channel, json);
    }

    public async IAsyncEnumerable<RunStatusEvent> SubscribeAsync(
        Guid runId,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var subscriber = _redis.GetSubscriber();
        var channel = RedisChannel.Literal($"run:{runId}");
        var bridge = Channel.CreateUnbounded<RunStatusEvent>();

        await subscriber.SubscribeAsync(channel, (_, message) =>
        {
            if (message.IsNullOrEmpty) return;
            var evt = JsonSerializer.Deserialize<RunStatusEvent>((string)message!, JsonOptions);
            if (evt is not null)
            {
                bridge.Writer.TryWrite(evt);
            }
        });

        try
        {
            await foreach (var evt in bridge.Reader.ReadAllAsync(ct))
            {
                yield return evt;
            }
        }
        finally
        {
            await subscriber.UnsubscribeAsync(channel);
            bridge.Writer.TryComplete();
        }
    }
}
