using FsCheck;
using FsCheck.Fluent;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Analysis;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 17: OPA result mapping and overall-status precedence
///
/// For any set of Rego policy outcomes, each outcome maps to a valid <see cref="PolicySeverity"/>
/// (Advisory, SoftMandatory, HardMandatory) and the overall status
/// (<c>passed</c>, <c>advisory_failed</c>, <c>soft_mandatory_failed</c>, <c>hard_mandatory_failed</c>)
/// is computed by the same precedence rule the existing policy engine applies — in particular any
/// hard-mandatory failure yields the same enforcement outcome as the existing engine.
///
/// Component under test: <c>OpaPolicyEngine.MapOutcomes</c> (pure, deterministic mapper).
///
/// **Validates: Requirements 16.2, 16.3, 16.5**
/// </summary>
public class OpaResultMappingPropertyTests
{
    private static readonly PolicySeverity[] AllSeverities =
    {
        PolicySeverity.Advisory,
        PolicySeverity.SoftMandatory,
        PolicySeverity.HardMandatory,
    };

    // Rego rule/namespace names as produced by the opa-eval and conftest paths.
    private static readonly string[] PolicyNames = { "terraform", "main", "aws.security", "cost" };

    // Resources are optional in the Rego metadata, so null is part of the input space.
    private static readonly string?[] Resources = { null, "aws_s3_bucket.logs", "aws_instance.web" };

    /// <summary>
    /// A single normalized Rego outcome. Severity and pass/fail are the two dimensions the mapper
    /// buckets on, so they are generated uniformly across the whole input space; the descriptive
    /// fields vary only enough to confirm they are carried through unchanged.
    /// </summary>
    private static Gen<OpaPolicyEngine.RegoOutcome> Outcome() =>
        from name in Gen.Elements(PolicyNames)
        from severity in Gen.Elements(AllSeverities)
        from passed in Gen.Elements(true, false)
        from resource in Gen.Elements(Resources)
        select new OpaPolicyEngine.RegoOutcome(name, severity, passed, resource, $"{name} rule outcome");

    /// <summary>
    /// Lists of outcomes, including the empty list (a clean plan / no Rego rules matched).
    /// </summary>
    private static Gen<List<OpaPolicyEngine.RegoOutcome>> Outcomes() =>
        Gen.ListOf(Outcome()).Select(items => items.ToList());

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 17")]
    public FsCheck.Property MapOutcomes_CountsAreExact_StatusFollowsPrecedence_AndEvaluationsRoundTrip()
    {
        return Prop.ForAll(Arb.From(Outcomes()), outcomes =>
        {
            var result = OpaPolicyEngine.MapOutcomes(outcomes);

            var expectedPassed = outcomes.Count(o => o.Passed);
            var expectedAdvisory = outcomes.Count(o => !o.Passed && o.Severity == PolicySeverity.Advisory);
            var expectedSoft = outcomes.Count(o => !o.Passed && o.Severity == PolicySeverity.SoftMandatory);
            var expectedHard = outcomes.Count(o => !o.Passed && o.Severity == PolicySeverity.HardMandatory);

            // Counts are exact and partition the outcome set (Requirement 16.3).
            Assert.Equal(outcomes.Count, result.TotalRules);
            Assert.Equal(expectedPassed, result.PassedCount);
            Assert.Equal(expectedAdvisory, result.FailedAdvisoryCount);
            Assert.Equal(expectedSoft, result.FailedSoftMandatoryCount);
            Assert.Equal(expectedHard, result.FailedHardMandatoryCount);
            Assert.Equal(
                result.TotalRules,
                result.PassedCount + result.FailedAdvisoryCount
                    + result.FailedSoftMandatoryCount + result.FailedHardMandatoryCount);

            // Overall status uses the existing engine's strict precedence:
            // hard > soft > advisory > passed (Requirements 16.3, 16.5).
            var expectedStatus =
                expectedHard > 0 ? "hard_mandatory_failed"
                : expectedSoft > 0 ? "soft_mandatory_failed"
                : expectedAdvisory > 0 ? "advisory_failed"
                : "passed";

            Assert.Equal(expectedStatus, result.OverallStatus);

            // Any hard-mandatory failure dominates regardless of what else is present, and the
            // status is "passed" exactly when nothing failed.
            Assert.Equal(expectedHard > 0, result.OverallStatus == "hard_mandatory_failed");
            Assert.Equal(
                expectedAdvisory + expectedSoft + expectedHard == 0,
                result.OverallStatus == "passed");

            // One rule evaluation per outcome, in order, with a valid severity name and matching
            // pass/fail (Requirements 16.2, 16.3).
            Assert.Equal(outcomes.Count, result.RuleEvaluations.Count);
            foreach (var (outcome, evaluation) in outcomes.Zip(result.RuleEvaluations))
            {
                Assert.Equal(outcome.Severity.ToString(), evaluation.Severity);
                Assert.True(Enum.TryParse<PolicySeverity>(evaluation.Severity, out var parsed));
                Assert.Contains(parsed, AllSeverities);
                Assert.Equal(outcome.Passed, evaluation.Passed);
                Assert.Equal(outcome.PolicyName, evaluation.RuleName);
                Assert.Equal(outcome.Resource, evaluation.ViolationResource);
            }

            return true;
        });
    }
}
