using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Redis;

public class QueueManager : IQueueManager
{
    private const string QueueKey = "terraform:execution:queue";
    private const string GlobalCounterKey = "terraform:concurrency:global";
    private const string PerEnvCounterPrefix = "terraform:concurrency:";

    private readonly IConnectionMultiplexer _redis;
    private readonly ExecutionConfig _config;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public QueueManager(IConnectionMultiplexer redis, IOptions<ExecutionConfig> config)
    {
        _redis = redis;
        _config = config.Value;
    }

    public async Task<QueuePosition> EnqueueAsync(QueuedExecution request, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var json = JsonSerializer.Serialize(request, JsonOptions);
        var length = await db.ListLeftPushAsync(QueueKey, json);
        var estimatedWaitMs = (int)length * _config.DefaultTimeoutMs / Math.Max(_config.Concurrency.GlobalLimit, 1);
        return new QueuePosition((int)length, estimatedWaitMs);
    }

    public async Task<QueuedExecution?> DequeueAsync(CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var value = await db.ListRightPopAsync(QueueKey);
        if (value.IsNullOrEmpty)
            return null;
        return JsonSerializer.Deserialize<QueuedExecution>((string)value!, JsonOptions);
    }

    public async Task RequeueAtHeadAsync(QueuedExecution request, CancellationToken ct = default)
    {
        // Jobs are pushed on the left and popped from the right, so the head is the right end.
        var db = _redis.GetDatabase();
        await db.ListRightPushAsync(QueueKey, JsonSerializer.Serialize(request, JsonOptions));
    }

    /// <summary>
    /// Counters expire if not touched for this long, so slots held by a crashed process are
    /// eventually released instead of blocking the queue forever.
    /// </summary>
    private TimeSpan SlotTtl => TimeSpan.FromMilliseconds(Math.Max(_config.DefaultTimeoutMs, 60_000) * 4L + _config.ApplyTimeoutMs);

    public async Task<bool> AcquireSlotAsync(EnvironmentName environment, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var globalCount = await db.StringIncrementAsync(GlobalCounterKey);
        await db.KeyExpireAsync(GlobalCounterKey, SlotTtl);

        if (globalCount > _config.Concurrency.GlobalLimit)
        {
            await db.StringDecrementAsync(GlobalCounterKey);
            return false;
        }

        var envKey = $"{PerEnvCounterPrefix}{environment.Value}";
        var envCount = await db.StringIncrementAsync(envKey);
        await db.KeyExpireAsync(envKey, SlotTtl);

        var perEnvLimit = _config.Concurrency.PerEnvironment.TryGetValue(environment.Value, out var limit)
            ? limit
            : _config.Concurrency.GlobalLimit;

        if (envCount > perEnvLimit)
        {
            await db.StringDecrementAsync(envKey);
            await db.StringDecrementAsync(GlobalCounterKey);
            return false;
        }

        return true;
    }

    public async Task ReleaseSlotAsync(EnvironmentName environment, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var envKey = $"{PerEnvCounterPrefix}{environment.Value}";
        // Never go below zero (a counter that expired while a run held a slot would otherwise go negative).
        if (await db.StringDecrementAsync(GlobalCounterKey) < 0) await db.StringSetAsync(GlobalCounterKey, 0, SlotTtl);
        if (await db.StringDecrementAsync(envKey) < 0) await db.StringSetAsync(envKey, 0, SlotTtl);
    }

    public async Task<QueueStatus> GetQueueStatusAsync(CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var queueLength = (int)await db.ListLengthAsync(QueueKey);
        var globalValue = await db.StringGetAsync(GlobalCounterKey);
        var globalActive = globalValue.IsNullOrEmpty ? 0 : (int)(long)globalValue;

        var perEnvLimits = new Dictionary<string, int>();
        foreach (var kvp in _config.Concurrency.PerEnvironment)
        {
            perEnvLimits[kvp.Key] = kvp.Value;
        }

        var estimatedWaitMs = queueLength * _config.DefaultTimeoutMs / Math.Max(_config.Concurrency.GlobalLimit, 1);

        return new QueueStatus(
            queueLength,
            estimatedWaitMs,
            globalActive,
            _config.Concurrency.GlobalLimit,
            perEnvLimits);
    }

    public Task UpdateConcurrencyLimitsAsync(ConcurrencyLimits limits, CancellationToken ct = default)
    {
        _config.Concurrency.GlobalLimit = limits.Global;
        _config.Concurrency.PerEnvironment = new Dictionary<string, int>(limits.PerEnvironment);
        return Task.CompletedTask;
    }
}
