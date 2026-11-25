using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.IntegrationTests.CrossFeature;

/// <summary>
/// Cross-feature integration test for the cost estimation flow (Requirement 16.1):
/// plan output → estimate (pricing lookup + cache) → display-ready breakdown.
///
/// Drives the real <see cref="CostEstimatorService"/> with a deterministic in-memory pricing
/// client, an in-memory pricing cache, and an in-memory estimate repository (mocked external
/// AWS Pricing API per the design's Testing Strategy).
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Flow", "CostEstimation")]
public class CostEstimationFlowTests
{
    private static (CostEstimatorService svc, FakeCostEstimateRepository repo) Build(FakePricingClient pricing)
    {
        var cache = new InMemoryPricingCache();
        var repo = new FakeCostEstimateRepository();
        return (new CostEstimatorService(pricing, cache, repo), repo);
    }

    private const string PlanJson = """
    {
      "resource_changes": [
        { "address": "aws_instance.web",   "type": "aws_instance",    "change": { "actions": ["create"] } },
        { "address": "aws_db_instance.db", "type": "aws_db_instance", "change": { "actions": ["update"] } },
        { "address": "aws_s3_bucket.old",  "type": "aws_s3_bucket",   "change": { "actions": ["delete"] } }
      ]
    }
    """;

    [Fact]
    public async Task Estimate_ProducesArithmeticallyConsistentBreakdown()
    {
        var pricing = new FakePricingClient
        {
            Prices =
            {
                ["aws_instance"] = 100.00m,
                ["aws_db_instance"] = 200.00m,
                ["aws_s3_bucket"] = 5.00m
            }
        };
        var (svc, repo) = Build(pricing);
        var runId = Guid.NewGuid();

        var breakdown = await svc.EstimateAsync(runId, PlanJson);

        Assert.Equal(CostBreakdown.StatusAvailable, breakdown.Status);
        Assert.Equal(CostBreakdown.CurrencyUsd, breakdown.Currency);

        // create → 100 after, modify → 200 after, destroy → 0 after.
        Assert.Equal(300.00m, breakdown.TotalMonthlyCost);
        // create → 0 before, modify → 200 before, destroy → 5 before.
        Assert.Equal(205.00m, breakdown.PreviousMonthlyCost);
        // 16.2/16.4: delta = total - previous.
        Assert.Equal(95.00m, breakdown.DeltaMonthlyCost);
        Assert.Equal(breakdown.TotalMonthlyCost - breakdown.PreviousMonthlyCost, breakdown.DeltaMonthlyCost);

        // 16.3 / Property 8: one group per resource type, each resource in exactly one group.
        Assert.Equal(3, breakdown.Groups.Count);
        Assert.All(breakdown.Groups, g => Assert.Single(g.Resources));
        Assert.Equal(breakdown.Groups.Count, breakdown.Groups.Select(g => g.ResourceType).Distinct().Count());

        // Total equals the sum of the per-group monthly costs (Property 7).
        Assert.Equal(breakdown.TotalMonthlyCost, breakdown.Groups.Sum(g => g.GroupMonthlyCost));

        // Per-resource deltas.
        var createLine = breakdown.Groups.Single(g => g.ResourceType == "aws_instance").Resources[0];
        Assert.Equal("create", createLine.DeltaType);
        Assert.Equal(100.00m, createLine.Delta);

        var modifyLine = breakdown.Groups.Single(g => g.ResourceType == "aws_db_instance").Resources[0];
        Assert.Equal("modify", modifyLine.DeltaType);
        Assert.Equal(0.00m, modifyLine.Delta);

        var destroyLine = breakdown.Groups.Single(g => g.ResourceType == "aws_s3_bucket").Resources[0];
        Assert.Equal("destroy", destroyLine.DeltaType);
        Assert.Equal(-5.00m, destroyLine.Delta);

        // The estimate is persisted for later display / history.
        Assert.NotNull(await repo.GetByRunIdAsync(runId));
    }

    [Fact]
    public async Task Estimate_CachesPricing_SoRepeatedTypesQueryTheApiOnce()
    {
        var pricing = new FakePricingClient { Prices = { ["aws_instance"] = 50.00m } };
        var (svc, _) = Build(pricing);

        var planTwoInstances = """
        {
          "resource_changes": [
            { "address": "aws_instance.a", "type": "aws_instance", "change": { "actions": ["create"] } },
            { "address": "aws_instance.b", "type": "aws_instance", "change": { "actions": ["create"] } }
          ]
        }
        """;

        var breakdown = await svc.EstimateAsync(Guid.NewGuid(), planTwoInstances);

        Assert.Equal(100.00m, breakdown.TotalMonthlyCost);
        // Second resource of the same type is served from cache — the API is hit exactly once.
        Assert.Equal(1, pricing.CallCount);
    }

    [Fact]
    public async Task Estimate_WhenNoPricingAvailable_MarksUnavailable()
    {
        var pricing = new FakePricingClient(); // no prices configured → every lookup misses
        var (svc, _) = Build(pricing);

        var breakdown = await svc.EstimateAsync(Guid.NewGuid(),
            """{ "resource_changes": [ { "address": "aws_instance.web", "type": "aws_instance", "change": { "actions": ["create"] } } ] }""");

        Assert.Equal(CostBreakdown.StatusUnavailable, breakdown.Status);
        Assert.False(string.IsNullOrEmpty(breakdown.UnavailableReason));
    }

    [Fact]
    public async Task Estimate_WhenPlanUnparseable_MarksUnavailable_WithoutThrowing()
    {
        var (svc, _) = Build(new FakePricingClient());

        var breakdown = await svc.EstimateAsync(Guid.NewGuid(), "this is not json");

        Assert.Equal(CostBreakdown.StatusUnavailable, breakdown.Status);
    }

    // ---- fakes ----

    private sealed class FakePricingClient : IAwsPricingApiClient
    {
        public Dictionary<string, decimal> Prices { get; } = new();
        public int CallCount { get; private set; }

        public Task<ResourcePricing?> GetPricingAsync(string resourceType, string region, CancellationToken ct = default)
        {
            CallCount++;
            if (Prices.TryGetValue(resourceType, out var monthly))
                return Task.FromResult<ResourcePricing?>(
                    new ResourcePricing(resourceType, region, monthly / 730m, monthly, DateTime.UtcNow));
            return Task.FromResult<ResourcePricing?>(null);
        }
    }

    private sealed class InMemoryPricingCache : IPricingCacheService
    {
        private readonly Dictionary<string, ResourcePricing> _cache = new();

        public Task<ResourcePricing?> GetCachedPricingAsync(string resourceType, string region, CancellationToken ct = default)
            => Task.FromResult(_cache.TryGetValue($"{resourceType}:{region}", out var p) ? p : null);

        public Task SetPricingAsync(string resourceType, string region, ResourcePricing pricing, CancellationToken ct = default)
        {
            _cache[$"{resourceType}:{region}"] = pricing;
            return Task.CompletedTask;
        }

        public Task<PricingCacheStatus> GetStatusAsync(CancellationToken ct = default)
            => Task.FromResult(new PricingCacheStatus(DateTime.UtcNow, _cache.Count, _cache.Count, new List<string>()));
    }

    private sealed class FakeCostEstimateRepository : ICostEstimateRepository
    {
        private readonly List<CostEstimate> _items = new();

        public Task<CostEstimate?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
            => Task.FromResult(_items.FirstOrDefault(e => e.RunId == runId));

        public Task<List<CostEstimate>> GetByWorkspaceAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
            => Task.FromResult(_items.Take(recentRuns).ToList());

        public Task<CostEstimate> AddAsync(CostEstimate estimate, CancellationToken ct = default)
        {
            _items.Add(estimate);
            return Task.FromResult(estimate);
        }
    }
}
