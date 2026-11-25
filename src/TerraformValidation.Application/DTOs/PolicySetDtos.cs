namespace TerraformValidation.Application.DTOs;

public record CreatePolicySetRequest(
    string Name,
    string? Description,
    Guid OrganizationId,
    string ScopeType,
    List<Guid>? WorkspaceIds,
    List<CreatePolicyRuleRequest> Rules);

public record CreatePolicyRuleRequest(
    string Name,
    string? Description,
    string Severity,
    string ConditionType,
    object ConditionParams);

public record PolicySetResponse(
    Guid Id,
    string Name,
    string? Description,
    bool IsEnabled,
    string ScopeType,
    List<Guid> WorkspaceIds,
    List<PolicyRuleResponse> Rules,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record PolicyRuleResponse(
    Guid Id,
    string Name,
    string? Description,
    string Severity,
    string ConditionType,
    object ConditionParams,
    int SortOrder);

public record PolicyEvaluationResponse(
    Guid Id,
    Guid RunId,
    string OverallStatus,
    DateTime EvaluatedAt,
    string? OverrideBy,
    DateTime? OverrideAt,
    PolicyResultSummary Summary,
    List<PolicySetResultGroup> PolicySetResults);

public record PolicyResultSummary(
    int TotalRules,
    int Passed,
    int AdvisoryFailed,
    int SoftMandatoryFailed,
    int HardMandatoryFailed);

public record PolicySetResultGroup(
    Guid PolicySetId,
    string PolicySetName,
    List<PolicyRuleResultResponse> Rules);

public record PolicyRuleResultResponse(
    Guid RuleId,
    string RuleName,
    string ConditionType,
    string Severity,
    string Status,
    object? ViolationDetails);

public record DryRunRequest(Guid RunId);

public record PolicyOverrideRequest(string? Comment);
