using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 2: Environment Variable Override Merge Precedence
///
/// For any workspace variable with environment-tier overrides, the merge SHALL return the
/// tier-specific override value when one exists for the current workspace environment, and fall
/// back to the base variable value when no override exists. Additionally, if the base variable (or
/// the override) has a sensitive flag, the override value SHALL be masked in all API responses.
///
/// Component under test: EnvironmentVariableOverrideService.ApplyTierOverrides (merge/fallback) and
/// EnvironmentVariableOverrideService.BuildOverrideViews (masking) - the pure decision logic that
/// backs MergeVariablesAsync / GetOverridesForDisplayAsync.
///
/// Validates: Requirements 9.2, 9.6
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "2: Environment Variable Override Merge Precedence")]
public class VariableOverrideMergePrecedencePropertyTests
{
    private static readonly string[] Tiers = { "development", "staging", "production" };

    /// <summary>A generated variable plus the set of tier overrides that exist for it.</summary>
    public sealed record OverrideScenario(
        string BaseValue,
        bool BaseSensitive,
        // Tier -> (overrideValue, overrideSensitive). Absent tiers have no override.
        IReadOnlyDictionary<string, (string Value, bool Sensitive)> Overrides,
        string CurrentTier);

    // Short token used to build values that are guaranteed distinct between base and override.
    private static Gen<string> Token() =>
        Gen.Choose(0, 999_999).Select(n => n.ToString("D6"));

    private static Gen<OverrideScenario> ScenarioGen()
    {
        var boolGen = Gen.Elements(true, false);

        return Token().SelectMany(baseTok =>
            boolGen.SelectMany(baseSensitive =>
            Gen.Elements(Tiers).SelectMany(currentTier =>
            {
                // For each tier independently decide whether an override exists and its sensitivity.
                Gen<(bool Exists, bool Sensitive, string Tok)> perTier =
                    boolGen.SelectMany(exists =>
                        boolGen.SelectMany(sensitive =>
                            Token().Select(tok => (exists, sensitive, tok))));

                return perTier.SelectMany(dev =>
                    perTier.SelectMany(stg =>
                        perTier.Select(prd =>
                        {
                            var raw = new (string Tier, bool Exists, bool Sensitive, string Tok)[]
                            {
                                ("development", dev.Exists, dev.Sensitive, dev.Tok),
                                ("staging", stg.Exists, stg.Sensitive, stg.Tok),
                                ("production", prd.Exists, prd.Sensitive, prd.Tok),
                            };

                            var overrides = new Dictionary<string, (string, bool)>();
                            foreach (var t in raw)
                            {
                                if (t.Exists)
                                {
                                    // Prefix guarantees the override value differs from the base value,
                                    // so "override takes priority" is a meaningful assertion.
                                    overrides[t.Tier] = ($"ovr-{t.Tier}-{t.Tok}", t.Sensitive);
                                }
                            }

                            return new OverrideScenario(
                                BaseValue: $"base-{baseTok}",
                                BaseSensitive: baseSensitive,
                                Overrides: overrides,
                                CurrentTier: currentTier);
                        })));
            })));
    }

    [Property(MaxTest = 200, Arbitrary = new[] { typeof(ScenarioArb) })]
    public Property OverrideTakesPrecedence_FallsBackToBase_AndMasksSensitive(OverrideScenario scenario)
    {
        var variableId = Guid.NewGuid();

        WorkspaceVariable NewBaseVar() => new()
        {
            Id = variableId,
            WorkspaceId = Guid.NewGuid(),
            Key = "region",
            Value = scenario.BaseValue,
            Category = "environment",
            Sensitive = scenario.BaseSensitive,
        };

        // Build the override entities exactly as they would be stored, keyed by variable + tier.
        var allOverrides = scenario.Overrides.Select(kvp => new EnvironmentVariableOverride
        {
            Id = Guid.NewGuid(),
            WorkspaceVariableId = variableId,
            EnvironmentTier = kvp.Key,
            Value = kvp.Value.Value,
            IsSensitive = kvp.Value.Sensitive,
        }).ToList();

        // --- Merge precedence / fallback (Requirement 9.2) ---
        // The service filters overrides to the current tier before applying them.
        var tierOverrides = allOverrides.Where(o => o.EnvironmentTier == scenario.CurrentTier).ToList();
        var baseVars = new List<WorkspaceVariable> { NewBaseVar() };
        EnvironmentVariableOverrideService.ApplyTierOverrides(baseVars, tierOverrides);
        var mergedVar = baseVars.Single();

        var hasOverrideForTier = scenario.Overrides.TryGetValue(scenario.CurrentTier, out var tierOverride);

        string expectedValue;
        bool expectedSensitive;
        if (hasOverrideForTier)
        {
            expectedValue = tierOverride.Value;                            // override takes priority
            expectedSensitive = scenario.BaseSensitive || tierOverride.Sensitive;
        }
        else
        {
            expectedValue = scenario.BaseValue;                            // fall back to base value
            expectedSensitive = scenario.BaseSensitive;
        }

        var mergeCorrect = mergedVar.Value == expectedValue && mergedVar.Sensitive == expectedSensitive;

        // --- Masking in API responses (Requirement 9.6) ---
        var sensitiveByVarId = new Dictionary<Guid, bool> { [variableId] = scenario.BaseSensitive };
        var views = EnvironmentVariableOverrideService.BuildOverrideViews(allOverrides, sensitiveByVarId);

        var maskingCorrect = views.Count == scenario.Overrides.Count && views.All(v =>
        {
            var expectMasked = scenario.BaseSensitive
                || scenario.Overrides[v.EnvironmentTier].Sensitive;
            return expectMasked
                // Sensitive overrides are masked and flagged sensitive in the API projection.
                ? v.Value == EnvironmentVariableOverrideService.MaskedValue && v.Sensitive
                // Non-sensitive overrides expose their real value and are never accidentally masked.
                : v.Value == scenario.Overrides[v.EnvironmentTier].Value && !v.Sensitive;
        });

        return (mergeCorrect && maskingCorrect).Label(
            $"tier={scenario.CurrentTier} hasOverride={hasOverrideForTier} " +
            $"expectedValue={expectedValue} actualValue={mergedVar.Value} " +
            $"expectedSensitive={expectedSensitive} actualSensitive={mergedVar.Sensitive} " +
            $"maskingCorrect={maskingCorrect}");
    }

    /// <summary>Registers the custom scenario generator for FsCheck.</summary>
    public static class ScenarioArb
    {
        public static Arbitrary<OverrideScenario> Scenarios() => Arb.From(ScenarioGen());
    }
}
