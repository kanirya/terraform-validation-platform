namespace TerraformValidation.Application.DTOs;

public record PolicyEvaluationResult(
    string OverallStatus,
    List<PolicyRuleEvaluation> RuleEvaluations,
    int TotalRules,
    int PassedCount,
    int FailedAdvisoryCount,
    int FailedSoftMandatoryCount,
    int FailedHardMandatoryCount)
{
    /// <summary>
    /// Overall status indicating the policy engine did not evaluate (e.g. OPA is unavailable).
    /// This maps to a non-failing run outcome in the orchestrator, alongside the existing
    /// <c>passed</c>/<c>advisory_failed</c>/<c>soft_mandatory_failed</c>/<c>hard_mandatory_failed</c>
    /// strings.
    /// </summary>
    public const string StatusSkipped = "skipped";

    /// <summary>
    /// Creates a <see cref="StatusSkipped"/> result for a run when policy evaluation could not be
    /// performed (e.g. the OPA engine is unavailable). The existing policy-result shape is
    /// preserved unchanged: no rule evaluations and zeroed counts, so no violations are reported
    /// and the run is not failed solely because policy evaluation was skipped (Requirement 16.4).
    /// The <paramref name="reason"/> is intended to be logged/telemetered by the caller; the DTO
    /// shape is intentionally not extended to carry it.
    /// </summary>
    public static PolicyEvaluationResult Skipped(Guid runId, string reason) =>
        new(
            OverallStatus: StatusSkipped,
            RuleEvaluations: new List<PolicyRuleEvaluation>(),
            TotalRules: 0,
            PassedCount: 0,
            FailedAdvisoryCount: 0,
            FailedSoftMandatoryCount: 0,
            FailedHardMandatoryCount: 0);
}

public record PolicyRuleEvaluation(
    Guid PolicySetId,
    string PolicySetName,
    Guid RuleId,
    string RuleName,
    string ConditionType,
    string Severity,
    bool Passed,
    string? ViolationResource,
    string? ViolationDescription);
