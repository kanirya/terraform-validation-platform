using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Redis;

public class CacheManager : ICacheManager
{
    private const string CacheKeyPrefix = "terraform:cache:";

    private readonly IConnectionMultiplexer _redis;
    private readonly CachingConfig _config;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public CacheManager(IConnectionMultiplexer redis, IOptions<CachingConfig> config)
    {
        _redis = redis;
        _config = config.Value;
    }

    public string ComputeCacheKey(string repo, string commitSha, EnvironmentName environment)
    {
        var input = $"{repo}:{commitSha}:{environment.Value}";
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    public async Task<CachedPlanResult?> GetCachedResultAsync(string cacheKey, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var value = await db.StringGetAsync($"{CacheKeyPrefix}{cacheKey}");
        if (value.IsNullOrEmpty)
            return null;
        return JsonSerializer.Deserialize<CachedPlanResult>((string)value!, JsonOptions);
    }

    public async Task SetCachedResultAsync(string cacheKey, CachedPlanResult result, int ttlSeconds, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var json = JsonSerializer.Serialize(result, JsonOptions);
        await db.StringSetAsync($"{CacheKeyPrefix}{cacheKey}", json, TimeSpan.FromSeconds(ttlSeconds));
    }

    public async Task InvalidateAsync(string cacheKey, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        await db.KeyDeleteAsync($"{CacheKeyPrefix}{cacheKey}");
    }

    public async Task InvalidateAllAsync(CancellationToken ct = default)
    {
        var endpoints = _redis.GetEndPoints();
        foreach (var endpoint in endpoints)
        {
            var server = _redis.GetServer(endpoint);
            var keys = server.Keys(pattern: $"{CacheKeyPrefix}*");
            var db = _redis.GetDatabase();
            foreach (var key in keys)
            {
                await db.KeyDeleteAsync(key);
            }
        }
    }
}
