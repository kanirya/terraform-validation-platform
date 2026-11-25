namespace TerraformValidation.Domain.Models;

public record StaticAnalysisData(
    bool HasCriticalFindings,
    bool Clean,
    List<LintIssueData> TflintErrors,
    List<LintIssueData> TflintWarnings,
    List<SecurityCheckData> CheckovPassed,
    List<SecurityCheckData> CheckovFailed);
