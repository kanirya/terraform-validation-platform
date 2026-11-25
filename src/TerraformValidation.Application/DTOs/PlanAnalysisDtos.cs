using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.DTOs;

public record PlanAnalysis(
    PlanSummary Summary,
    List<ResourceChange> ResourceChanges,
    List<DriftIndicator> DriftIndicators,
    RiskLevel OverallRiskLevel);

public record PlanSummary(int TotalChanges, int Creates, int Updates, int Destroys);

public record ResourceChange(
    string Address,
    string ResourceType,
    string ChangeType,
    RiskLevel RiskLevel,
    Dictionary<string, object>? Before,
    Dictionary<string, object>? After,
    List<string> RiskReasons);

public record DriftIndicator(string Address, string Description, List<string> DriftedAttributes);
