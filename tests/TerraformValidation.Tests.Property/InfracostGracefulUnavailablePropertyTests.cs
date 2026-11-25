using FsCheck;
using FsCheck.Fluent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Property 16: Infracost graceful-unavailable never fails the run.
///
/// For any condition in which the Infracost binary/API key is absent or estimation raises an
/// error, <see cref="InfracostCostEstimator.EstimateAsync"/> returns a <see cref="CostBreakdown"/>
/// with status <c>unavailable</c> and a non-empty reason, and never propagates an exception to the
/// caller. The existing contract is preserved: monetary values are zeroed, the currency is USD, and
/// the resource groups are empty.
///
/// **Validates: Requirements 15.3, 15.4**
///
/// Tag: Feature: platform-hardening, Property 16: Infracost graceful-unavailable never fails the run
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
[Trait(PlatformHardeningTags.TraitName, "16-Infracost-Graceful-Unavailable")]
public class InfracostGracefulUnavailablePropertyTests
{
    // ----- Stubs -----

    // Persistence is irrelevant to the property (the estimator swallows persistence failures);
    // AddAsync is a no-op that echoes the entity back.
    private sealed class StubRepository : ICostEstimateRepository
    {
        public Task<CostEstimate?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
            => Task.FromResult<CostEstimate?>(null);

        public Task<List<CostEstimate>> GetByWorkspaceAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
            => Task.FromResult(new List<CostEstimate>());

        public Task<CostEstimate> AddAsync(CostEstimate estimate, CancellationToken ct = default)
            => Task.FromResult(estimate);
    }

    private sealed class StubPricingCache : IPricingCacheService
    {
        public Task<ResourcePricing?> GetCachedPricingAsync(string resourceType, string region, CancellationToken ct = default)
            => Task.FromResult<ResourcePricing?>(null);

        public Task SetPricingAsync(string resourceType, string region, ResourcePricing pricing, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<PricingCacheStatus> GetStatusAsync(CancellationToken ct = default)
            => Task.FromResult(new PricingCacheStatus(DateTime.UtcNow, 0, 0, new List<string>()));
    }

    // ----- Unavailable-configuration model -----

    private enum UnavailableKind
    {
        /// <summary>No API key configured at all (Requirement 15.3).</summary>
        NullApiKey,

        /// <summary>API key present but blank, i.e. effectively absent (Requirement 15.3).</summary>
        BlankApiKey,

        /// <summary>API key present, explicit Infracost path pointing at a binary that does not exist (Requirement 15.3).</summary>
        MissingBinaryPath,

        /// <summary>API key present, no path configured so the default <c>infracost</c> binary is used (Requirement 15.3).</summary>
        DefaultBinaryAbsent,

        /// <summary>API key present, path pointing at a real file that is not a runnable binary, so estimation errors (Requirement 15.4).</summary>
        NotAnExecutable
    }

    private sealed record UnavailableConfig(UnavailableKind Kind, CostEstimation Options);

    // A real file that exists but cannot be executed, used to drive the estimation-error path.
    private static readonly Lazy<string> NonExecutableFile = new(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"infracost-not-an-exe-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "this is not a binary");
        return path;
    });

    // True when an "infracost" binary is resolvable on PATH. If it is, the DefaultBinaryAbsent
    // variant would actually shell out to a working Infracost, so that variant is redirected to a
    // nonexistent path instead and the property stays deterministic on any machine.
    private static readonly Lazy<bool> InfracostOnPath = new(() =>
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVar)) return false;

        var candidates = OperatingSystem.IsWindows()
            ? new[] { "infracost.exe", "infracost.cmd", "infracost.bat", "infracost" }
            : new[] { "infracost" };

        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var candidate in candidates)
            {
                try
                {
                    if (File.Exists(Path.Combine(dir.Trim('"'), candidate))) return true;
                }
                catch
                {
                    // Unusable PATH entry; ignore.
                }
            }
        }

        return false;
    });

    private static string NonexistentBinaryPath() =>
        Path.Combine(Path.GetTempPath(), $"infracost-missing-{Guid.NewGuid():N}", "infracost");

    private static Gen<UnavailableConfig> UnavailableConfigGen() =>
        from kind in Gen.Elements(Enum.GetValues<UnavailableKind>())
        from currency in Gen.Elements<string?>(null, "", "USD", "EUR")
        select new UnavailableConfig(kind, BuildOptions(kind, currency));

    private static CostEstimation BuildOptions(UnavailableKind kind, string? currency) => kind switch
    {
        UnavailableKind.NullApiKey => new CostEstimation
        {
            Engine = "infracost",
            ApiKey = null,
            InfracostPath = NonexistentBinaryPath(),
            Currency = currency
        },
        UnavailableKind.BlankApiKey => new CostEstimation
        {
            Engine = "infracost",
            ApiKey = "   ",
            InfracostPath = null,
            Currency = currency
        },
        UnavailableKind.MissingBinaryPath => new CostEstimation
        {
            Engine = "infracost",
            ApiKey = "test-api-key",
            InfracostPath = NonexistentBinaryPath(),
            Currency = currency
        },
        UnavailableKind.DefaultBinaryAbsent => new CostEstimation
        {
            Engine = "infracost",
            ApiKey = "test-api-key",
            // Unset path => the estimator falls back to the default "infracost" binary. Only leave
            // it unset when no such binary is installed, otherwise use a nonexistent path.
            InfracostPath = InfracostOnPath.Value ? NonexistentBinaryPath() : null,
            Currency = currency
        },
        UnavailableKind.NotAnExecutable => new CostEstimation
        {
            Engine = "infracost",
            ApiKey = "test-api-key",
            InfracostPath = NonExecutableFile.Value,
            Currency = currency
        },
        _ => new CostEstimation()
    };

    // ----- Plan JSON generator -----

    // Arbitrary plan JSON inputs: empty, blank, malformed, truncated, and free-form random text
    // alongside well-formed plan documents. None of these may change the outcome.
    private static Gen<string> PlanJsonGen()
    {
        var fixtures = Gen.Elements(
            "",
            "   ",
            "{",
            "not json at all",
            "null",
            "[]",
            "{\"resource_changes\":[]}",
            "{\"resource_changes\":[{\"address\":\"aws_instance.web\",\"type\":\"aws_instance\"}]}",
            "{\"projects\":[{\"breakdown\":{\"resources\":[]}}]}");

        var randomText = ArbMap.Default.GeneratorFor<string>().Where(s => s is not null);

        return Gen.Frequency((3, fixtures), (1, randomText));
    }

    private sealed record Scenario(UnavailableConfig Config, string PlanJson, Guid RunId);

    private static Gen<Scenario> ScenarioGen() =>
        from config in UnavailableConfigGen()
        from planJson in PlanJsonGen()
        from runId in ArbMap.Default.GeneratorFor<Guid>()
        select new Scenario(config, planJson, runId);

    [PlatformHardeningProperty]
    public FsCheck.Property Infracost_Unavailable_Never_Fails_The_Run()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var estimator = new InfracostCostEstimator(
                Options.Create(scenario.Config.Options),
                new StubRepository(),
                new StubPricingCache(),
                NullLogger<InfracostCostEstimator>.Instance);

            CostBreakdown breakdown;
            try
            {
                breakdown = estimator
                    .EstimateAsync(scenario.RunId, scenario.PlanJson)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception ex)
            {
                // (15.3, 15.4) An exception reaching the caller could fail the run.
                return false.Label(
                    $"kind={scenario.Config.Kind} threw {ex.GetType().Name}: {ex.Message}");
            }

            // (15.3, 15.4) Status is unavailable with a non-empty reason.
            var statusUnavailable = breakdown.Status == CostBreakdown.StatusUnavailable;
            var hasReason = !string.IsNullOrWhiteSpace(breakdown.UnavailableReason);

            // Existing CostBreakdown contract is preserved: zeroed money, USD, no groups.
            var zeroed = breakdown.TotalMonthlyCost == 0m
                && breakdown.PreviousMonthlyCost == 0m
                && breakdown.DeltaMonthlyCost == 0m;
            var noGroups = breakdown.Groups is not null && breakdown.Groups.Count == 0;
            var currencyUsd = breakdown.Currency == CostBreakdown.CurrencyUsd;
            var identityOk = breakdown.RunId == scenario.RunId && breakdown.EstimateId != Guid.Empty;

            return (statusUnavailable && hasReason && zeroed && noGroups && currencyUsd && identityOk)
                .Label($"kind={scenario.Config.Kind} status={breakdown.Status} " +
                       $"reason='{breakdown.UnavailableReason}' total={breakdown.TotalMonthlyCost} " +
                       $"previous={breakdown.PreviousMonthlyCost} delta={breakdown.DeltaMonthlyCost} " +
                       $"groups={breakdown.Groups?.Count} currency={breakdown.Currency} " +
                       $"statusUnavailable={statusUnavailable} hasReason={hasReason} zeroed={zeroed} " +
                       $"noGroups={noGroups} currencyUsd={currencyUsd} identityOk={identityOk}");
        });
    }
}
