using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 8: Cost Breakdown Resource Grouping
///
/// For any plan, the Cost_Breakdown SHALL group resources by resource type such that:
///   - every resource within a group shares the same resource type,
///   - no resource appears in more than one group, and
///   - every resource from the plan appears in exactly one group.
///
/// Component under test: CostEstimatorService.EstimateAsync (grouping in BuildBreakdown).
///
/// Validates: Requirements 16.3
/// </summary>
public class CostBreakdownResourceGroupingPropertyTests
{
    // A pool of resource types: some priced, some unpriced. Grouping must be
    // independent of pricing availability, so we mix both.
    private static readonly string[] ResourceTypes =
    {
        "aws_instance",
        "aws_db_instance",
        "aws_s3_bucket",
        "aws_lambda_function",
        "aws_ecs_service",
        "aws_vpc",
        "aws_iam_role",
    };

    private static readonly string[] Actions = { "create", "update", "delete", "no-op" };

    // Generates a plan as a list of (resourceType, action) pairs. Addresses are
    // assigned deterministically per resource so every resource is uniquely
    // identifiable. Duplicate resource types are intentionally common so grouping
    // has real work to do.
    private static Gen<List<(string Type, string Action)>> PlanResources()
    {
        var one =
            from type in Gen.Elements(ResourceTypes)
            from action in Gen.Elements(Actions)
            select (type, action);

        return Gen.ListOf(one).Select(seq => seq.ToList());
    }

    [Property(MaxTest = 100)]
    public Property ResourcesAreGroupedByType_WithNoOverlapAndNoLoss()
    {
        return Prop.ForAll(Arb.From(PlanResources()), resources =>
        {
            // Build unique addresses for each planned resource change.
            var planned = resources
                .Select((r, i) => (Address: $"{r.Type}.r{i}", r.Type, r.Action))
                .ToList();

            var planJson = BuildPlanJson(planned);
            var service = BuildService();

            var breakdown = service
                .EstimateAsync(Guid.NewGuid(), planJson)
                .GetAwaiter().GetResult();

            // 1. Every resource within a group shares the group's resource type.
            foreach (var group in breakdown.Groups)
            {
                if (group.Resources.Any(line => line.ResourceType != group.ResourceType))
                    return false;
            }

            // 2. No resource type appears in more than one group (groups partition by type).
            var groupTypes = breakdown.Groups.Select(g => g.ResourceType).ToList();
            if (groupTypes.Count != groupTypes.Distinct().Count())
                return false;

            // 3a. No resource (by address) appears in more than one group.
            var allLineAddresses = breakdown.Groups
                .SelectMany(g => g.Resources)
                .Select(line => line.Address)
                .ToList();
            if (allLineAddresses.Count != allLineAddresses.Distinct().Count())
                return false;

            // 3b. Every planned resource appears in exactly one group (no loss, no extras).
            var plannedAddresses = planned.Select(p => p.Address).ToHashSet();
            var groupedAddresses = allLineAddresses.ToHashSet();
            if (!plannedAddresses.SetEquals(groupedAddresses))
                return false;

            return true;
        });
    }

    private static string BuildPlanJson(List<(string Address, string Type, string Action)> planned)
    {
        var changes = planned.Select(p => new
        {
            address = p.Address,
            type = p.Type,
            change = new { actions = ActionArray(p.Action) }
        });

        return JsonSerializer.Serialize(new { resource_changes = changes });
    }

    private static string[] ActionArray(string action) => action switch
    {
        "create" => new[] { "create" },
        "delete" => new[] { "delete" },
        "update" => new[] { "update" },
        _ => new[] { "no-op" },
    };

    private static CostEstimatorService BuildService()
        => new(new FakePricingApi(), new FakePricingCache(), new FakeCostEstimateRepo());

    // Returns a price for a subset of types (deterministic by type) and null for
    // the rest, so both priced and unpriced resources flow through grouping.
    private sealed class FakePricingApi : IAwsPricingApiClient
    {
        public Task<ResourcePricing?> GetPricingAsync(string resourceType, string region, CancellationToken ct = default)
        {
            var priced = resourceType is "aws_instance" or "aws_db_instance" or "aws_lambda_function";
            var pricing = priced
                ? new ResourcePricing(resourceType, region, 0.05m, 36.50m, DateTime.UtcNow)
                : null;
            return Task.FromResult(pricing);
        }
    }

    private sealed class FakePricingCache : IPricingCacheService
    {
        private readonly Dictionary<string, ResourcePricing> _store = new();

        public Task<ResourcePricing?> GetCachedPricingAsync(string resourceType, string region, CancellationToken ct = default)
            => Task.FromResult(_store.TryGetValue(Key(resourceType, region), out var p) ? p : null);

        public Task SetPricingAsync(string resourceType, string region, ResourcePricing pricing, CancellationToken ct = default)
        {
            _store[Key(resourceType, region)] = pricing;
            return Task.CompletedTask;
        }

        public Task<PricingCacheStatus> GetStatusAsync(CancellationToken ct = default)
            => Task.FromResult(new PricingCacheStatus(DateTime.UtcNow, _store.Count, _store.Count, new List<string>()));

        private static string Key(string type, string region) => $"{type}|{region}";
    }

    private sealed class FakeCostEstimateRepo : ICostEstimateRepository
    {
        public Task<CostEstimate?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
            => Task.FromResult<CostEstimate?>(null);

        public Task<List<CostEstimate>> GetByWorkspaceAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
            => Task.FromResult(new List<CostEstimate>());

        public Task<CostEstimate> AddAsync(CostEstimate estimate, CancellationToken ct = default)
            => Task.FromResult(estimate);
    }
}
