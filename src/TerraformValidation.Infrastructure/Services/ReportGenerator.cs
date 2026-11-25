using System.Text;
using System.Text.Json;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Services;

public class ReportGenerator : IReportGenerator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public ReportDto Generate(ReportInput input)
    {
        var planSummary = input.PlanAnalysis?.Summary;
        var resourceChanges = input.PlanAnalysis?.ResourceChanges;
        var policyViolations = input.PolicyResult?.Violations;
        var costEstimate = input.CostEstimate;
        var executionLogs = input.ExecutionResult?.Logs;
        var staticAnalysis = input.StaticAnalysisResult;

        var report = new ReportDto(
            Id: Guid.NewGuid(),
            RunId: input.RunId,
            PlanSummary: planSummary,
            RiskClassifications: resourceChanges,
            PolicyViolations: policyViolations,
            CostEstimation: costEstimate,
            StaticAnalysis: staticAnalysis,
            ExecutionLogs: executionLogs,
            MarkdownContent: null,
            CreatedAt: DateTime.UtcNow);

        // Generate markdown and attach it
        var markdown = ToMarkdown(report);
        return report with { MarkdownContent = markdown };
    }

    public string ToMarkdown(ReportDto report)
    {
        var sb = new StringBuilder();

        // Header
        sb.AppendLine($"# Terraform Validation Report");
        sb.AppendLine($"**Run ID:** {report.RunId}");
        sb.AppendLine($"**Generated:** {report.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();

        // Plan Summary
        if (report.PlanSummary is not null)
        {
            sb.AppendLine("## Plan Summary");
            sb.AppendLine("| Metric | Count |");
            sb.AppendLine("|--------|-------|");
            sb.AppendLine($"| Creates | {report.PlanSummary.Creates} |");
            sb.AppendLine($"| Updates | {report.PlanSummary.Updates} |");
            sb.AppendLine($"| Destroys | {report.PlanSummary.Destroys} |");
            sb.AppendLine($"| **Total** | **{report.PlanSummary.TotalChanges}** |");
            sb.AppendLine();
        }

        // Policy Violations
        if (report.PolicyViolations is { Count: > 0 })
        {
            sb.AppendLine("## Policy Violations");
            foreach (var v in report.PolicyViolations)
            {
                sb.AppendLine($"- **{v.RuleName}** — {v.Resource}: {v.Description} (Severity: {v.Severity})");
            }
            sb.AppendLine();
        }

        // Cost Estimation
        if (report.CostEstimation is not null)
        {
            sb.AppendLine("## Cost Estimation");
            sb.AppendLine($"- Total Monthly Cost: {report.CostEstimation.Currency} {report.CostEstimation.TotalMonthlyCost:F2}");
            sb.AppendLine($"- Monthly Delta: {report.CostEstimation.Currency} {report.CostEstimation.TotalMonthlyDelta:F2}");
            if (report.CostEstimation.CostSpikeDetected)
                sb.AppendLine("- ⚠️ **Cost spike detected!**");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public string ToJson(ReportDto report)
    {
        return JsonSerializer.Serialize(report, JsonOptions);
    }

    public ReportDto ParseJson(string json)
    {
        return JsonSerializer.Deserialize<ReportDto>(json, JsonOptions)
               ?? throw new InvalidOperationException("Failed to deserialize report JSON.");
    }
}
