using System.Text.Json;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Services;

public class CostEstimatorService : ICostEstimatorService
{
    private const string DefaultRegion = "us-east-1";

    private readonly IAwsPricingApiClient _pricing;
    private readonly IPricingCacheService _cache;
    private readonly ICostEstimateRepository _repo;

    public CostEstimatorService(IAwsPricingApiClient pricing, IPricingCacheService cache, ICostEstimateRepository repo)
    {
        _pricing = pricing; _cache = cache; _repo = repo;
    }

    public async Task<CostBreakdown> EstimateAsync(Guid runId, string planJson, CancellationToken ct = default)
    {
        List<ComputedResource> computed;
        try
        {
            computed = await ComputeResourcesAsync(planJson, ct);
        }
        catch
        {
            // Never block the run: an unparseable plan yields an "unavailable" estimate.
            var failed = await SaveEstimate(runId, 0m, 0m, 0m, CostBreakdown.StatusUnavailable,
                "Failed to parse plan output", new List<ResourceCostItem>(), ct);
            return BuildBreakdown(failed, new List<ComputedResource>());
        }

        // Determine overall availability. A priceable resource is one that is not being destroyed
        // (destroys always resolve to $0 after the change regardless of pricing).
        var priceable = computed.Where(r => r.DeltaType != "destroy").ToList();
        var status = CostBreakdown.StatusAvailable;
        string? reason = null;
        if (priceable.Count > 0 && priceable.All(r => !r.PricingAvailable))
        {
            // No pricing could be resolved for any priceable resource: mark unavailable but keep going.
            status = CostBreakdown.StatusUnavailable;
            reason = "Pricing data unavailable";
        }

        var total = Round(computed.Sum(r => r.MonthlyCost));
        var previous = Round(computed.Sum(r => r.PreviousCost));
        var delta = Round(total - previous);

        var items = computed.Select(r => new ResourceCostItem
        {
            Id = Guid.NewGuid(),
            Address = r.Address,
            ResourceType = r.ResourceType,
            MonthlyCost = r.MonthlyCost,
            PreviousCost = r.DeltaType == "create" ? null : r.PreviousCost,
            DeltaType = r.DeltaType
        }).ToList();

        var estimate = await SaveEstimate(runId, total, previous, delta, status, reason, items, ct);
        return BuildBreakdown(estimate, computed);
    }

    public Task<List<CostEstimate>> GetHistoryAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
        => _repo.GetByWorkspaceAsync(workspaceId, recentRuns, ct);

    public async Task RefreshPricingCacheAsync(CancellationToken ct = default)
    {
        var commonTypes = new[] { "aws_instance", "aws_db_instance", "aws_s3_bucket", "aws_lambda_function", "aws_ecs_service" };
        foreach (var type in commonTypes)
            await FetchAndCachePricingAsync(type, DefaultRegion, ct);
    }

    public Task<PricingCacheStatus> GetCacheStatusAsync(CancellationToken ct = default)
        => _cache.GetStatusAsync(ct);

    private async Task<List<ComputedResource>> ComputeResourcesAsync(string planJson, CancellationToken ct)
    {
        var results = new List<ComputedResource>();
        using var doc = JsonDocument.Parse(planJson);

        if (!doc.RootElement.TryGetProperty("resource_changes", out var changes)
            || changes.ValueKind != JsonValueKind.Array)
        {
            return results;
        }

        foreach (var change in changes.EnumerateArray())
        {
            var address = change.TryGetProperty("address", out var addr) ? addr.GetString() ?? "" : "";
            var type = change.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            var actions = change.GetProperty("change").GetProperty("actions");
            var deltaType = DetermineDeltaType(actions);

            // Look up pricing (cache first, then API). A miss anywhere leaves us with no price.
            var pricing = await _cache.GetCachedPricingAsync(type, DefaultRegion, ct)
                          ?? await FetchAndCachePricingAsync(type, DefaultRegion, ct);

            var pricingAvailable = pricing is not null;
            var unitCost = Round(pricing?.MonthlyPrice ?? 0m);

            // Compute before/after monthly cost based on the kind of change (Requirement 16.4).
            var (monthly, previous) = deltaType switch
            {
                "create" => (unitCost, 0m),        // nothing before, unitCost after
                "destroy" => (0m, unitCost),        // unitCost before, nothing after
                _ => (unitCost, unitCost),          // modify / no-change: same type & region pricing
            };

            results.Add(new ComputedResource(address, type, monthly, previous, deltaType, pricingAvailable));
        }

        return results;
    }

    private async Task<ResourcePricing?> FetchAndCachePricingAsync(string type, string region, CancellationToken ct)
    {
        var pricing = await _pricing.GetPricingAsync(type, region, ct);
        if (pricing is not null)
            await _cache.SetPricingAsync(type, region, pricing, ct);
        return pricing;
    }

    private async Task<CostEstimate> SaveEstimate(Guid runId, decimal total, decimal? prev, decimal? delta, string status, string? reason, List<ResourceCostItem> resources, CancellationToken ct)
    {
        var estimate = new CostEstimate
        {
            Id = Guid.NewGuid(), RunId = runId, TotalMonthlyCost = total,
            PreviousMonthlyCost = prev, DeltaMonthlyCost = delta,
            Status = status, UnavailableReason = reason,
            CreatedAt = DateTime.UtcNow, Resources = resources
        };
        foreach (var r in resources) r.CostEstimateId = estimate.Id;
        return await _repo.AddAsync(estimate, ct);
    }

    private static CostBreakdown BuildBreakdown(CostEstimate estimate, List<ComputedResource> computed)
    {
        // Group resources by resource type so each group shares a single type and no resource
        // appears in more than one group (Requirement 16.3, Property 8).
        var groups = computed
            .GroupBy(r => r.ResourceType, StringComparer.Ordinal)
            .Select(g =>
            {
                var lines = g
                    .Select(r => new ResourceCostLine(
                        r.Address, r.ResourceType, r.MonthlyCost, r.PreviousCost,
                        Round(r.MonthlyCost - r.PreviousCost), r.DeltaType, r.PricingAvailable))
                    .ToList();

                return new ResourceTypeGroup(
                    g.Key,
                    Round(lines.Sum(l => l.MonthlyCost)),
                    Round(lines.Sum(l => l.Delta)),
                    lines);
            })
            .OrderBy(g => g.ResourceType, StringComparer.Ordinal)
            .ToList();

        return new CostBreakdown(
            estimate.Id,
            estimate.RunId,
            estimate.TotalMonthlyCost,
            estimate.PreviousMonthlyCost ?? 0m,
            estimate.DeltaMonthlyCost ?? 0m,
            CostBreakdown.CurrencyUsd,
            estimate.Status,
            estimate.UnavailableReason,
            groups,
            estimate.CreatedAt);
    }

    private static string DetermineDeltaType(JsonElement actions)
    {
        var arr = actions.EnumerateArray().Select(a => a.GetString()).ToList();
        if (arr.Contains("create") && !arr.Contains("delete")) return "create";
        if (arr.Contains("delete") && !arr.Contains("create")) return "destroy";
        if (arr.Contains("update")) return "modify";
        return "no-change";
    }

    // Round to USD two decimal precision (Requirement 16.7).
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private readonly record struct ComputedResource(
        string Address, string ResourceType, decimal MonthlyCost, decimal PreviousCost, string DeltaType, bool PricingAvailable);
}
