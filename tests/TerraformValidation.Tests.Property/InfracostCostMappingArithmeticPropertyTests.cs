using System.Globalization;
using System.Text.Json.Nodes;
using FsCheck;
using FsCheck.Fluent;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Property 15: Infracost cost mapping arithmetic consistency.
///
/// Tag: Feature: platform-hardening, Property 15: Infracost cost mapping arithmetic consistency
///
/// *For any* Infracost breakdown result, the mapped <see cref="CostBreakdown"/> satisfies:
/// total monthly cost equals the sum of the resource line monthly costs (and of the group
/// monthly costs), previous total equals the sum of the line previous costs, delta equals
/// total minus previous, every group's totals equal the sums over its own lines, every line's
/// delta equals its monthly cost minus its previous cost (under the mapper's two-decimal
/// rounding), the groups partition the lines with no line in two groups, and currency is
/// populated per the existing contract.
///
/// Component: <c>InfracostCostEstimator.MapInfracostJson</c> — the pure, deterministic mapper
/// from an <c>infracost breakdown --format json</c> document to the existing
/// <see cref="CostBreakdown"/> contract.
///
/// **Validates: Requirements 15.1, 15.2**
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
[Trait(PlatformHardeningTags.TraitName, "Property 15")]
public class InfracostCostMappingArithmeticPropertyTests
{
    // Rounds exactly as the mapper does.
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static bool IsTwoDecimal(decimal value) => value == Round(value);

    // ----- Scenario model -----

    /// <summary>A resource as it appears in a generated Infracost document.</summary>
    private sealed record ResourceSpec(
        string Address,
        string? ExplicitResourceType,
        bool InBreakdown,
        bool InPast,
        decimal? AfterCost,
        decimal? BeforeCost,
        bool CostAsString,
        bool OmitCostProperty,
        int ProjectIndex);

    private sealed record RawSpec(
        string TypeName,
        int AddressStyle,
        string? ExplicitResourceType,
        bool InBreakdown,
        bool InPast,
        decimal? AfterCost,
        decimal? BeforeCost,
        bool CostAsString,
        bool OmitCostProperty,
        int ProjectIndex);

    private sealed record Scenario(
        List<ResourceSpec> Resources,
        int ProjectCount,
        string? RootCurrency,
        string? CurrencyOverride);

    // ----- Generators -----

    private static readonly string[] TypeNames =
    {
        "aws_instance", "aws_db_instance", "aws_s3_bucket", "aws_lambda_function", "google_compute_instance"
    };

    /// <summary>
    /// A monthly cost with up to four decimal places (Infracost emits sub-cent precision), so the
    /// mapper's two-decimal rounding is genuinely exercised rather than being an identity.
    /// </summary>
    private static Gen<decimal> CostGen() =>
        from cents in Gen.Choose(0, 500_000)
        from subCent in Gen.Choose(0, 99)
        select (cents / 100m) + (subCent / 10_000m);

    /// <summary>A cost, or <c>null</c> (~1 in 8) modelling a resource Infracost could not price.</summary>
    private static Gen<decimal?> OptionalCostGen() =>
        from roll in Gen.Choose(0, 7)
        from cost in CostGen()
        select roll == 0 ? (decimal?)null : cost;

    private static readonly Gen<bool> BoolGen = Gen.Elements(true, false);

    // Presence mix: changed resources (both breakdowns), creates (breakdown only),
    // destroys (past only), and the rare resource in neither breakdown.
    private static Gen<(bool InBreakdown, bool InPast)> PresenceGen() =>
        Gen.Frequency(
            (4, Gen.Constant((InBreakdown: true, InPast: true))),
            (3, Gen.Constant((InBreakdown: true, InPast: false))),
            (2, Gen.Constant((InBreakdown: false, InPast: true))),
            (1, Gen.Constant((InBreakdown: false, InPast: false))));

    private static Gen<string?> ExplicitTypeGen() =>
        Gen.Frequency(
            (2, Gen.Constant<string?>(null)),
            (2, Gen.Elements<string?>(TypeNames)),
            (1, Gen.Constant<string?>("aws_cloudwatch_log_group")));

    private static Gen<RawSpec> RawSpecGen(int projectCount) =>
        from typeName in Gen.Elements(TypeNames)
        from addressStyle in Gen.Choose(0, 2)
        from explicitType in ExplicitTypeGen()
        from presence in PresenceGen()
        from after in OptionalCostGen()
        from before in OptionalCostGen()
        from asString in BoolGen
        from omit in BoolGen
        from projectIndex in Gen.Choose(0, projectCount - 1)
        select new RawSpec(
            typeName, addressStyle, explicitType,
            presence.InBreakdown, presence.InPast,
            after, before, asString, omit, projectIndex);

    private static Gen<Scenario> ScenarioGen() =>
        from projectCount in Gen.Choose(1, 3)
        from count in Gen.Choose(0, 12)
        from raw in Gen.ListOf(RawSpecGen(projectCount), count)
        from rootCurrency in Gen.Frequency(
            (2, Gen.Constant<string?>(null)),
            (1, Gen.Elements<string?>("USD", "EUR", "GBP")))
        from currencyOverride in Gen.Frequency(
            (3, Gen.Constant<string?>(null)),
            (1, Gen.Elements<string?>("USD", "JPY")))
        select new Scenario(WithAddresses(raw), projectCount, rootCurrency, currencyOverride);

    // Addresses are made unique by index so each generated resource maps to exactly one line.
    private static List<ResourceSpec> WithAddresses(IEnumerable<RawSpec> raw)
    {
        var result = new List<ResourceSpec>();
        var index = 0;
        foreach (var r in raw)
        {
            var address = r.AddressStyle switch
            {
                0 => $"{r.TypeName}.r{index}",
                1 => $"module.m{index}.{r.TypeName}.r{index}",
                _ => $"{r.TypeName}.r{index}[0]"
            };

            result.Add(new ResourceSpec(
                address,
                r.ExplicitResourceType,
                r.InBreakdown,
                r.InPast,
                r.AfterCost,
                r.BeforeCost,
                r.CostAsString,
                r.OmitCostProperty,
                r.ProjectIndex));
            index++;
        }

        return result;
    }

    // ----- Infracost document builder -----

    private static string BuildInfracostJson(Scenario scenario)
    {
        var projects = new JsonArray();

        for (var p = 0; p < scenario.ProjectCount; p++)
        {
            var project = scenario.Resources.Where(r => r.ProjectIndex == p).ToList();
            var current = project.Where(r => r.InBreakdown).ToList();
            var past = project.Where(r => r.InPast).ToList();

            var node = new JsonObject
            {
                ["name"] = $"project-{p}",
                ["breakdown"] = new JsonObject { ["resources"] = BuildResources(current, isCurrent: true) }
            };

            // Infracost omits pastBreakdown when there is no prior state.
            if (past.Count > 0)
                node["pastBreakdown"] = new JsonObject { ["resources"] = BuildResources(past, isCurrent: false) };

            projects.Add(node);
        }

        var root = new JsonObject
        {
            ["version"] = "0.2",
            ["projects"] = projects
        };

        if (scenario.RootCurrency is not null)
            root["currency"] = scenario.RootCurrency;

        return root.ToJsonString();
    }

    private static JsonArray BuildResources(IEnumerable<ResourceSpec> specs, bool isCurrent)
    {
        var array = new JsonArray();

        foreach (var spec in specs)
        {
            var resource = new JsonObject { ["name"] = spec.Address };

            if (isCurrent && spec.ExplicitResourceType is not null)
                resource["resourceType"] = spec.ExplicitResourceType;

            var cost = isCurrent ? spec.AfterCost : spec.BeforeCost;
            if (cost is null)
            {
                // Unpriced resources come through either as an explicit null or an absent property.
                if (!spec.OmitCostProperty)
                    resource["monthlyCost"] = null;
            }
            else if (spec.CostAsString)
            {
                // Infracost emits monetary values as strings.
                resource["monthlyCost"] = cost.Value.ToString("0.####", CultureInfo.InvariantCulture);
            }
            else
            {
                resource["monthlyCost"] = JsonValue.Create(cost.Value);
            }

            resource["costComponents"] = new JsonArray();
            array.Add(resource);
        }

        return array;
    }

    // ----- Property -----

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 15")]
    public FsCheck.Property MappedBreakdown_IsArithmeticallyConsistent()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var json = BuildInfracostJson(scenario);
            var runId = Guid.NewGuid();

            var breakdown = InfracostCostEstimator.MapInfracostJson(runId, json, scenario.CurrencyOverride);

            var lines = breakdown.Groups.SelectMany(g => g.Resources).ToList();

            // Raw (pre-rounding) expectations straight from the generated document: a resource
            // absent from a breakdown contributes 0 on that side, as does an unpriced one.
            var expected = scenario.Resources
                .Where(r => r.InBreakdown || r.InPast)
                .ToDictionary(
                    r => r.Address,
                    r => (
                        RawMonthly: r.InBreakdown ? r.AfterCost ?? 0m : 0m,
                        RawPrevious: r.InPast ? r.BeforeCost ?? 0m : 0m),
                    StringComparer.Ordinal);

            // (15.1) Exactly the resources present in the document are mapped to lines.
            var addressesMatch = lines.Count == expected.Count
                && lines.Select(l => l.Address).OrderBy(a => a, StringComparer.Ordinal)
                    .SequenceEqual(expected.Keys.OrderBy(a => a, StringComparer.Ordinal), StringComparer.Ordinal);

            // (15.2) Each line's monthly/previous cost is the rounded source value and its delta
            // is the rounded difference of the source values.
            var lineValuesMatch = addressesMatch && lines.All(l =>
            {
                var (rawMonthly, rawPrevious) = expected[l.Address];
                return l.MonthlyCost == Round(rawMonthly)
                    && l.PreviousCost == Round(rawPrevious)
                    && l.Delta == Round(rawMonthly - rawPrevious);
            });

            // (15.2) Each line's delta reconciles with its own reported cost figures. The mapper
            // derives the delta from the raw (sub-cent) source values and rounds once, so the
            // reported delta may differ from the difference of the two independently rounded
            // figures by at most the one-cent rounding granularity.
            var lineDeltasReconcile = lines.All(l =>
                Math.Abs(l.Delta - (l.MonthlyCost - l.PreviousCost)) <= 0.01m);

            // (15.1, 15.2) Totals equal the sums over the lines, and delta = total - previous.
            var sumMonthly = Round(lines.Sum(l => l.MonthlyCost));
            var sumPrevious = Round(lines.Sum(l => l.PreviousCost));
            var totalMatches = breakdown.TotalMonthlyCost == sumMonthly;
            var previousMatches = breakdown.PreviousMonthlyCost == sumPrevious;
            var deltaMatches = breakdown.DeltaMonthlyCost
                == Round(breakdown.TotalMonthlyCost - breakdown.PreviousMonthlyCost);

            // Total equals the sum of the group monthly costs exactly (design Property 15). The
            // aggregate delta is summed from rounded totals while group deltas are summed from
            // per-line deltas rounded once from raw values, so the two agree up to one cent of
            // rounding drift per line plus one cent on the aggregate.
            var groupSumsMatchTotal =
                breakdown.TotalMonthlyCost == Round(breakdown.Groups.Sum(g => g.GroupMonthlyCost))
                && Math.Abs(breakdown.DeltaMonthlyCost - Round(breakdown.Groups.Sum(g => g.GroupDelta)))
                    <= (0.01m * lines.Count) + 0.01m;

            // Each group's totals are the sums over its own lines.
            var groupTotalsMatch = breakdown.Groups.All(g =>
                g.GroupMonthlyCost == Round(g.Resources.Sum(l => l.MonthlyCost))
                && g.GroupDelta == Round(g.Resources.Sum(l => l.Delta)));

            // Groups partition the lines by resource type: no line in two groups, no duplicate
            // resource type, and every member line carries its group's resource type.
            var partitionOk =
                lines.Select(l => l.Address).Distinct(StringComparer.Ordinal).Count() == lines.Count
                && breakdown.Groups.Select(g => g.ResourceType).Distinct(StringComparer.Ordinal).Count()
                    == breakdown.Groups.Count
                && breakdown.Groups.All(g => g.Resources.All(l => l.ResourceType == g.ResourceType));

            // (15.1) Currency is populated per the existing contract: override wins, else the
            // document's currency, else USD. Status is available for a successful mapping.
            var expectedCurrency = scenario.CurrencyOverride
                ?? scenario.RootCurrency
                ?? CostBreakdown.CurrencyUsd;
            var currencyOk = breakdown.Currency == expectedCurrency
                && breakdown.Status == CostBreakdown.StatusAvailable
                && breakdown.UnavailableReason is null
                && breakdown.RunId == runId;

            // Two-decimal precision throughout.
            var precisionOk =
                IsTwoDecimal(breakdown.TotalMonthlyCost)
                && IsTwoDecimal(breakdown.PreviousMonthlyCost)
                && IsTwoDecimal(breakdown.DeltaMonthlyCost)
                && breakdown.Groups.All(g => IsTwoDecimal(g.GroupMonthlyCost) && IsTwoDecimal(g.GroupDelta))
                && lines.All(l => IsTwoDecimal(l.MonthlyCost) && IsTwoDecimal(l.PreviousCost) && IsTwoDecimal(l.Delta));

            return (addressesMatch && lineValuesMatch && lineDeltasReconcile
                    && totalMatches && previousMatches && deltaMatches
                    && groupSumsMatchTotal && groupTotalsMatch && partitionOk
                    && currencyOk && precisionOk)
                .Label(
                    $"resources={scenario.Resources.Count} projects={scenario.ProjectCount} lines={lines.Count} " +
                    $"groups={breakdown.Groups.Count} total={breakdown.TotalMonthlyCost} sumMonthly={sumMonthly} " +
                    $"previous={breakdown.PreviousMonthlyCost} sumPrevious={sumPrevious} delta={breakdown.DeltaMonthlyCost} " +
                    $"addresses={addressesMatch} lineValues={lineValuesMatch} lineDeltas={lineDeltasReconcile} " +
                    $"total={totalMatches} prev={previousMatches} deltaOk={deltaMatches} groupSums={groupSumsMatchTotal} " +
                    $"groupTotals={groupTotalsMatch} partition={partitionOk} currency={currencyOk} precision={precisionOk}");
        });
    }
}
