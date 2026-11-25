using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.DTOs;

public record ReportInput(
    Guid RunId,
    Guid CorrelationId,
    EnvironmentName Environment,
    ExecutionResult ExecutionResult,
    PlanAnalysis? PlanAnalysis,
    PolicyResult? PolicyResult,
    StaticAnalysisResult StaticAnalysisResult,
    CostEstimate? CostEstimate);

public record ReportDto(
    Guid Id,
    Guid RunId,
    PlanSummary? PlanSummary,
    List<ResourceChange>? RiskClassifications,
    List<PolicyViolation>? PolicyViolations,
    CostEstimate? CostEstimation,
    StaticAnalysisResult? StaticAnalysis,
    List<ExecutionLogEntry>? ExecutionLogs,
    string? MarkdownContent,
    DateTime CreatedAt);
