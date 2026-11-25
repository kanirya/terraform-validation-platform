using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class WorkerManager : IWorkerManager
{
    private const string WorkerKeyPrefix = "terraform:workers:";

    private readonly IConnectionMultiplexer _redis;
    private readonly WorkerConfig _config;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public WorkerManager(IConnectionMultiplexer redis, IOptions<WorkerConfig> config)
    {
        _redis = redis;
        _config = config.Value;
    }

    public async Task RegisterWorkerAsync(string workerId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var status = new WorkerStatus(
            WorkerId: workerId,
            Status: "active",
            CurrentRunId: null,
            RegisteredAt: DateTime.UtcNow,
            LastHeartbeat: DateTime.UtcNow);

        var json = JsonSerializer.Serialize(status, JsonOptions);
        var ttl = TimeSpan.FromMilliseconds(_config.HeartbeatIntervalMs * 3);
        await db.StringSetAsync($"{WorkerKeyPrefix}{workerId}", json, ttl);
    }

    public async Task DeregisterWorkerAsync(string workerId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        await db.KeyDeleteAsync($"{WorkerKeyPrefix}{workerId}");
    }

    public async Task<List<WorkerStatus>> GetWorkerStatusAsync(CancellationToken ct = default)
    {
        var workers = new List<WorkerStatus>();
        var endpoints = _redis.GetEndPoints();

        foreach (var endpoint in endpoints)
        {
            var server = _redis.GetServer(endpoint);
            var keys = server.Keys(pattern: $"{WorkerKeyPrefix}*");
            var db = _redis.GetDatabase();

            foreach (var key in keys)
            {
                var value = await db.StringGetAsync(key);
                if (!value.IsNullOrEmpty)
                {
                    var status = JsonSerializer.Deserialize<WorkerStatus>((string)value!, JsonOptions);
                    if (status is not null)
                        workers.Add(status);
                }
            }
        }

        return workers;
    }

    public int GetDesiredWorkerCount(int queueLength)
    {
        int desired;

        if (queueLength > _config.ScaleUpThreshold)
            desired = _config.MaxWorkers;
        else if (queueLength < _config.ScaleDownThreshold)
            desired = _config.MinWorkers;
        else
            desired = Math.Max(_config.MinWorkers, queueLength);

        return Math.Clamp(desired, _config.MinWorkers, _config.MaxWorkers);
    }
}
