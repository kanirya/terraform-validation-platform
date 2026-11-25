namespace TerraformValidation.Domain.Models;

public record LintIssueData(string FilePath, int Line, string Description, string Severity);
