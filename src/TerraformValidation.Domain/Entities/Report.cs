using TerraformValidation.Domain.Models;

namespace TerraformValidation.Domain.Entities;

public class Report
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public PlanSummary? PlanSummary { get; set; }
    public List<RiskClassification>? RiskClassifications { get; set; }
    public List<PolicyViolationData>? PolicyViolations { get; set; }
    public CostEstimateData? CostEstimation { get; set; }
    public StaticAnalysisData StaticAnalysis { get; set; } = null!;
    public List<ExecutionLogEntry> ExecutionLogs { get; set; } = new();
    public string? MarkdownContent { get; set; }
    public DateTime CreatedAt { get; set; }

    // Navigation
    public Run Run { get; set; } = null!;
}
