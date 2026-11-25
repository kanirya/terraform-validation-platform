namespace TerraformValidation.Application.DTOs;

public record StaticAnalysisResult(
    LintResult Tflint,
    SecurityScanResult Checkov,
    bool HasCriticalFindings,
    bool Clean);

public record LintResult(List<LintIssue> Errors, List<LintIssue> Warnings);

public record LintIssue(string FilePath, int Line, string Description, string Severity);

public record SecurityScanResult(List<SecurityCheck> Passed, List<SecurityCheck> Failed);

public record SecurityCheck(string CheckId, string Resource, string Description, string Severity);
