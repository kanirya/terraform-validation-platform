using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Redis;

public class RateLimiter : IRateLimiter
{
    private const string KeyPrefix = "terraform:ratelimit:";

    private readonly IConnectionMultiplexer _redis;
    private readonly RateLimitingConfig _config;

    public RateLimiter(IConnectionMultiplexer redis, IOptions<RateLimitingConfig> config)
    {
        _redis = redis;
        _config = config.Value;
    }

    public async Task<RateLimitResult> CheckLimitAsync(RateLimitKey key, CancellationToken ct = default)
    {
        var window = GetWindow(key.Type);
        var redisKey = $"{KeyPrefix}{key.Type}:{key.Identifier}";
        var db = _redis.GetDatabase();

        var count = await db.StringIncrementAsync(redisKey);

        if (count == 1)
        {
            await db.KeyExpireAsync(redisKey, TimeSpan.FromMilliseconds(window.WindowMs));
        }

        var ttl = await db.KeyTimeToLiveAsync(redisKey);
        var resetAt = DateTime.UtcNow.Add(ttl ?? TimeSpan.FromMilliseconds(window.WindowMs));
        var remaining = Math.Max(0, window.MaxRequests - (int)count);
        var allowed = count <= window.MaxRequests;

        int? retryAfterMs = allowed ? null : (int)(ttl?.TotalMilliseconds ?? window.WindowMs);

        return new RateLimitResult(allowed, remaining, resetAt, retryAfterMs);
    }

    public async Task<int> GetRemainingQuotaAsync(RateLimitKey key, CancellationToken ct = default)
    {
        var window = GetWindow(key.Type);
        var redisKey = $"{KeyPrefix}{key.Type}:{key.Identifier}";
        var db = _redis.GetDatabase();

        var value = await db.StringGetAsync(redisKey);
        var currentCount = value.IsNullOrEmpty ? 0 : (int)(long)value;

        return Math.Max(0, window.MaxRequests - currentCount);
    }

    private RateLimitWindow GetWindow(string type) => type.ToLowerInvariant() switch
    {
        "user" => _config.PerUser,
        "ip" => _config.PerIp,
        _ => _config.PerUser
    };
}
