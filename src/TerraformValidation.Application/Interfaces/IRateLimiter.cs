using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IRateLimiter
{
    Task<RateLimitResult> CheckLimitAsync(RateLimitKey key, CancellationToken ct = default);
    Task<int> GetRemainingQuotaAsync(RateLimitKey key, CancellationToken ct = default);
}
