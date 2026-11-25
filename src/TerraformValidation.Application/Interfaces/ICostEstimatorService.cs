using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Application.Interfaces;

public interface ICostEstimatorService
{
    Task<CostBreakdown> EstimateAsync(Guid runId, string planJson, CancellationToken ct = default);
    Task<List<CostEstimate>> GetHistoryAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default);
    Task RefreshPricingCacheAsync(CancellationToken ct = default);
    Task<PricingCacheStatus> GetCacheStatusAsync(CancellationToken ct = default);
}

public interface IAwsPricingApiClient
{
    Task<ResourcePricing?> GetPricingAsync(string resourceType, string region, CancellationToken ct = default);
}

public interface IPricingCacheService
{
    Task<ResourcePricing?> GetCachedPricingAsync(string resourceType, string region, CancellationToken ct = default);
    Task SetPricingAsync(string resourceType, string region, ResourcePricing pricing, CancellationToken ct = default);
    Task<PricingCacheStatus> GetStatusAsync(CancellationToken ct = default);
}

public record ResourcePricing(string ResourceType, string Region, decimal HourlyPrice, decimal MonthlyPrice, DateTime FetchedAt);
public record PricingCacheStatus(DateTime LastUpdated, int CachedResourceTypes, int TotalResourceTypes, List<string> MissingTypes);
