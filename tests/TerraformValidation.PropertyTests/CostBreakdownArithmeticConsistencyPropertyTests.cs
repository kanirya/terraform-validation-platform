using System.Text;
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
/// Property 7: Cost Breakdown Arithmetic Consistency.
///
/// For any plan output with resource costs, the total monthly cost SHALL equal the sum
/// of all individual per-resource monthly costs, the delta SHALL equal total minus
/// previous total, and each per-resource delta SHALL equal its new cost minus its
/// previous cost. All values SHALL be represented in USD with exactly two decimal
/// precision.
///
/// Component: CostEstimatorService.EstimateAsync.
///
/// **Validates: Requirements 16.2, 16.4, 16.7**
///
/// Tag: Feature: enterprise-platform-complete, Property 7: Cost Breakdown Arithmetic Consistency
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "7-Cost-Breakdown-Arithmetic-Consistency")]
public class CostBreakdownArithmeticConsistencyPropertyTests
{
    // Round exactly as the production service does (Requirement 16.7).
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static bool IsTwoDecimal(decimal value) => value == Round(value);

    // ----- Fakes -----

    // Pricing client backed by a per-resource-type price map. A null entry models a
    // resource type for which no pricing could be resolved (yields $0 monthly cost).
    private sealed class FakePricingClient : IAwsPricingApiClient
    {
        private readonly IReadOnlyDictionary<string, decimal?> _prices;
        public FakePricingClient(IReadOnlyDictionary<string, decimal?> prices) => _prices = prices;

        public Task<ResourcePricing?> GetPricingAsync(string resourceType, string region, CancellationToken ct = default)
        {
            if (_prices.TryGetValue(resourceType, out var monthly) && monthly is { } m)
            {
                var pricing = new ResourcePricing(resourceType, region, m / 730m, m, DateTime.UtcNow);
                return Task.FromResult<ResourcePricing?>(pricing);
            }
            return Task.FromResult<ResourcePricing?>(null);
        }
    }

    // Cache that always misses so every lookup flows through the pricing client.
    private sealed class FakeCache : IPricingCacheService
    {
        public Task<ResourcePricing?> GetCachedPricingAsync(string resourceType, string region, CancellationToken ct = default)
            => Task.FromResult<ResourcePricing?>(null);

        public Task SetPricingAsync(string resourceType, string region, ResourcePricing pricing, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<PricingCacheStatus> GetStatusAsync(CancellationToken ct = default)
            => Task.FromResult(new PricingCacheStatus(DateTime.UtcNow, 0, 0, new List<string>()));
    }

    private sealed class FakeRepository : ICostEstimateRepository
    {
        public Task<CostEstimate?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
            => Task.FromResult<CostEstimate?>(null);

        public Task<List<CostEstimate>> GetByWorkspaceAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
            => Task.FromResult(new List<CostEstimate>());

        // The service assigns identity fields itself; just echo the entity back.
        public Task<CostEstimate> AddAsync(CostEstimate estimate, CancellationToken ct = default)
            => Task.FromResult(estimate);
    }

    // ----- Generators -----

    private static readonly string[] ResourceTypes =
        { "aws_instance", "aws_db_instance", "aws_s3_bucket", "aws_lambda_function", "aws_ecs_service" };

    private static readonly string[] Actions = { "create", "update", "delete", "no-op" };

    private sealed record ResourceSpec(string Type, string Action);

    // A price with up to three decimal places so rounding-to-two is genuinely exercised,
    // or null (roughly 1 in 10) to model an unpriced resource type.
    private static Gen<decimal?> PriceGen() =>
        Gen.Choose(0, 500_000).SelectMany(cents =>          // whole cents 0.00 .. 5000.00
            Gen.Choose(0, 9).SelectMany(thousandths =>       // extra thousandths digit
                Gen.Choose(0, 9).Select(nullRoll =>
                    nullRoll == 0
                        ? (decimal?)null
                        : cents / 100m + thousandths / 1000m)));

    private static Gen<Dictionary<string, decimal?>> PriceMapGen() =>
        PriceGen().SelectMany(p0 =>
        PriceGen().SelectMany(p1 =>
        PriceGen().SelectMany(p2 =>
        PriceGen().SelectMany(p3 =>
        PriceGen().Select(p4 =>
            new Dictionary<string, decimal?>
            {
                [ResourceTypes[0]] = p0,
                [ResourceTypes[1]] = p1,
                [ResourceTypes[2]] = p2,
                [ResourceTypes[3]] = p3,
                [ResourceTypes[4]] = p4,
            })))));

    private static Gen<ResourceSpec> ResourceSpecGen() =>
        Gen.Elements(ResourceTypes).SelectMany(type =>
            Gen.Elements(Actions).Select(action => new ResourceSpec(type, action)));

    private sealed record Scenario(Dictionary<string, decimal?> Prices, List<ResourceSpec> Resources);

    private static Gen<Scenario> ScenarioGen() =>
        PriceMapGen().SelectMany(prices =>
            Gen.ListOf(ResourceSpecGen()).Select(resources =>
                new Scenario(prices, resources.ToList())));

    private static string BuildPlanJson(List<ResourceSpec> resources)
    {
        var changes = new List<object>();
        for (var i = 0; i < resources.Count; i++)
        {
            var r = resources[i];
            changes.Add(new
            {
                address = $"{r.Type}.r{i}",
                type = r.Type,
                change = new { actions = new[] { r.Action } }
            });
        }
        return JsonSerializer.Serialize(new { resource_changes = changes });
    }

    [Property(MaxTest = 200)]
    public Property CostBreakdown_IsArithmeticallyConsistent()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var service = new CostEstimatorService(
                new FakePricingClient(scenario.Prices),
                new FakeCache(),
                new FakeRepository());

            var planJson = BuildPlanJson(scenario.Resources);
            var breakdown = service.EstimateAsync(Guid.NewGuid(), planJson).GetAwaiter().GetResult();

            var lines = breakdown.Groups.SelectMany(g => g.Resources).ToList();

            // (16.2) Total equals the sum of every per-resource monthly cost.
            var sumMonthly = Round(lines.Sum(l => l.MonthlyCost));
            var totalMatches = breakdown.TotalMonthlyCost == sumMonthly;

            // (16.4) Delta equals total minus previous total.
            var sumPrevious = Round(lines.Sum(l => l.PreviousCost));
            var previousMatches = breakdown.PreviousMonthlyCost == sumPrevious;
            var deltaMatches = breakdown.DeltaMonthlyCost == Round(breakdown.TotalMonthlyCost - breakdown.PreviousMonthlyCost);

            // (16.4) Each per-resource delta equals its new cost minus its previous cost.
            var lineDeltasMatch = lines.All(l => l.Delta == Round(l.MonthlyCost - l.PreviousCost));

            // Group totals are consistent with their member lines.
            var groupTotalsMatch = breakdown.Groups.All(g =>
                g.GroupMonthlyCost == Round(g.Resources.Sum(l => l.MonthlyCost))
                && g.GroupDelta == Round(g.Resources.Sum(l => l.Delta)));

            // (16.7) USD currency with exactly two decimal precision on every value.
            var currencyUsd = breakdown.Currency == "USD";
            var precisionOk =
                IsTwoDecimal(breakdown.TotalMonthlyCost)
                && IsTwoDecimal(breakdown.PreviousMonthlyCost)
                && IsTwoDecimal(breakdown.DeltaMonthlyCost)
                && breakdown.Groups.All(g => IsTwoDecimal(g.GroupMonthlyCost) && IsTwoDecimal(g.GroupDelta))
                && lines.All(l => IsTwoDecimal(l.MonthlyCost) && IsTwoDecimal(l.PreviousCost) && IsTwoDecimal(l.Delta));

            return (totalMatches && previousMatches && deltaMatches && lineDeltasMatch
                    && groupTotalsMatch && currencyUsd && precisionOk)
                .Label($"resources={scenario.Resources.Count} total={breakdown.TotalMonthlyCost} sumMonthly={sumMonthly} " +
                       $"previous={breakdown.PreviousMonthlyCost} sumPrevious={sumPrevious} delta={breakdown.DeltaMonthlyCost} " +
                       $"totalMatches={totalMatches} previousMatches={previousMatches} deltaMatches={deltaMatches} " +
                       $"lineDeltas={lineDeltasMatch} groupTotals={groupTotalsMatch} currency={currencyUsd} precision={precisionOk}");
        });
    }
}
