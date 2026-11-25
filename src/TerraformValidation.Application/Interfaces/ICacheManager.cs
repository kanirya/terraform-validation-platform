using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

public interface ICacheManager
{
    string ComputeCacheKey(string repo, string commitSha, EnvironmentName environment);
    Task<CachedPlanResult?> GetCachedResultAsync(string cacheKey, CancellationToken ct = default);
    Task SetCachedResultAsync(string cacheKey, CachedPlanResult result, int ttlSeconds, CancellationToken ct = default);
    Task InvalidateAsync(string cacheKey, CancellationToken ct = default);
    Task InvalidateAllAsync(CancellationToken ct = default);
}
