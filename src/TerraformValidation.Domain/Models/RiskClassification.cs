using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Models;

public record RiskClassification(
    string Address,
    string ResourceType,
    string ChangeType,
    RiskLevel RiskLevel,
    List<string> RiskReasons);
