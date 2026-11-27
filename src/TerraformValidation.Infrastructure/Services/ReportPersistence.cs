using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>Maps generated reports to the stored <see cref="Report"/> entity and policy results to report violations.</summary>
public static class ReportPersistence
{
    public static Report ToEntity(ReportDto dto)
    {
        var sa = dto.StaticAnalysis;
        return new Report
        {
            Id = dto.Id,
            RunId = dto.RunId,
            PlanSummary = dto.PlanSummary is null
                ? null
                : new Domain.Models.PlanSummary(dto.PlanSummary.TotalChanges, dto.PlanSummary.Creates, dto.PlanSummary.Updates, dto.PlanSummary.Destroys),
            RiskClassifications = dto.RiskClassifications?
                .Select(rc => new RiskClassification(rc.Address, rc.ResourceType, rc.ChangeType, rc.RiskLevel, rc.RiskReasons))
                .ToList(),
            PolicyViolations = dto.PolicyViolations?
                .Select(v => new PolicyViolationData(v.RuleName, v.Resource, v.Description, v.Severity))
                .ToList(),
            CostEstimation = dto.CostEstimation is null
                ? null
                : new CostEstimateData(
                    dto.CostEstimation.TotalMonthlyCost,
                    dto.CostEstimation.TotalMonthlyDelta,
                    dto.CostEstimation.Resources.Select(r => new ResourceCostData(r.ResourceName, r.MonthlyCost, r.MonthlyDelta, r.Unit)).ToList(),
                    dto.CostEstimation.CostSpikeDetected,
                    dto.CostEstimation.Currency),
            StaticAnalysis = sa is null
                ? new StaticAnalysisData(false, false, new(), new(), new(), new(), new() { "Static analysis did not run." })
                : new StaticAnalysisData(
                    sa.HasCriticalFindings,
                    sa.Clean,
                    sa.Tflint.Errors.Select(ToData).ToList(),
                    sa.Tflint.Warnings.Select(ToData).ToList(),
                    sa.Checkov.Passed.Select(ToData).ToList(),
                    sa.Checkov.Failed.Select(ToData).ToList(),
                    sa.Notices),
            ExecutionLogs = dto.ExecutionLogs ?? new(),
            MarkdownContent = dto.MarkdownContent,
            CreatedAt = dto.CreatedAt,
        };
    }

    /// <summary>
    /// Converts a policy-set evaluation into the report's violation list. Every failed rule is a
    /// violation; its severity (advisory / soft-mandatory / hard-mandatory) is kept so consumers can
    /// decide how to treat it.
    /// </summary>
    public static PolicyResult? ToPolicyResult(PolicyEvaluationResult? evaluation)
    {
        if (evaluation is null) return null;
        var violations = evaluation.RuleEvaluations
            .Where(r => !r.Passed)
            .Select(r => new PolicyViolation(
                r.RuleName,
                r.ViolationResource ?? "(plan)",
                r.ViolationDescription ?? $"Rule '{r.RuleName}' failed",
                r.Severity))
            .ToList();
        return new PolicyResult(violations.Count == 0, violations, evaluation.TotalRules);
    }

    private static LintIssueData ToData(LintIssue i) => new(i.FilePath, i.Line, i.Description, i.Severity);
    private static SecurityCheckData ToData(SecurityCheck c) => new(c.CheckId, c.Resource, c.Description, c.Severity);
}
