namespace TerraformValidation.Application.DTOs;

/// <param name="Clean">True only when both tools ran and reported nothing.</param>
/// <param name="Notices">Why a tool did not run or its output could not be read. A non-empty list means the scan is incomplete.</param>
public record StaticAnalysisResult(
    LintResult Tflint,
    SecurityScanResult Checkov,
    bool HasCriticalFindings,
    bool Clean,
    List<string>? Notices = null);

public record LintResult(List<LintIssue> Errors, List<LintIssue> Warnings);

public record LintIssue(string FilePath, int Line, string Description, string Severity);

public record SecurityScanResult(List<SecurityCheck> Passed, List<SecurityCheck> Failed);

public record SecurityCheck(string CheckId, string Resource, string Description, string Severity);
