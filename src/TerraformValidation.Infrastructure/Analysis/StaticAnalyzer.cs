using System.Diagnostics;
using System.Text.Json;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Analysis;

public class StaticAnalyzer : IStaticAnalyzer
{
    public async Task<StaticAnalysisResult> AnalyzeAsync(string sourceDir, CancellationToken ct = default)
    {
        var tflintResult = await RunTflintAsync(sourceDir, ct);
        var checkovResult = await RunCheckovAsync(sourceDir, ct);

        var hasCriticalFindings = checkovResult.Failed
            .Any(c => c.Severity.Equals("high", StringComparison.OrdinalIgnoreCase) ||
                       c.Severity.Equals("critical", StringComparison.OrdinalIgnoreCase));

        var clean = tflintResult.Errors.Count == 0 && checkovResult.Failed.Count == 0;

        return new StaticAnalysisResult(tflintResult, checkovResult, hasCriticalFindings, clean);
    }

    private static async Task<LintResult> RunTflintAsync(string sourceDir, CancellationToken ct)
    {
        var errors = new List<LintIssue>();
        var warnings = new List<LintIssue>();

        try
        {
            var (exitCode, stdout, _) = await RunProcessAsync("tflint", $"--format=json --chdir={sourceDir}", sourceDir, ct);

            if (string.IsNullOrWhiteSpace(stdout))
                return new LintResult(errors, warnings);

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;

            if (root.TryGetProperty("issues", out var issues) && issues.ValueKind == JsonValueKind.Array)
            {
                foreach (var issue in issues.EnumerateArray())
                {
                    var filePath = string.Empty;
                    var line = 0;

                    if (issue.TryGetProperty("range", out var range) &&
                        range.TryGetProperty("filename", out var filename))
                    {
                        filePath = filename.GetString() ?? string.Empty;
                        if (range.TryGetProperty("start", out var start) &&
                            start.TryGetProperty("line", out var lineElement))
                        {
                            line = lineElement.GetInt32();
                        }
                    }

                    var description = issue.TryGetProperty("message", out var msg)
                        ? msg.GetString() ?? string.Empty
                        : string.Empty;

                    var severity = issue.TryGetProperty("severity", out var sev)
                        ? sev.GetString() ?? "warning"
                        : "warning";

                    var lintIssue = new LintIssue(filePath, line, description, severity);

                    if (severity.Equals("error", StringComparison.OrdinalIgnoreCase))
                        errors.Add(lintIssue);
                    else
                        warnings.Add(lintIssue);
                }
            }
        }
        catch (FileNotFoundException)
        {
            // tflint not installed — gracefully return empty results
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // ENOENT — tflint not found on PATH
        }

        return new LintResult(errors, warnings);
    }

    private static async Task<SecurityScanResult> RunCheckovAsync(string sourceDir, CancellationToken ct)
    {
        var passed = new List<SecurityCheck>();
        var failed = new List<SecurityCheck>();

        try
        {
            var (exitCode, stdout, _) = await RunProcessAsync("checkov", $"-d {sourceDir} --output json --compact", sourceDir, ct);

            if (string.IsNullOrWhiteSpace(stdout))
                return new SecurityScanResult(passed, failed);

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;

            // Checkov may return an array of results or a single object
            var results = root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray().ToList()
                : new List<JsonElement> { root };

            foreach (var result in results)
            {
                if (result.TryGetProperty("results", out var resultsObj))
                {
                    if (resultsObj.TryGetProperty("passed_checks", out var passedChecks) &&
                        passedChecks.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var check in passedChecks.EnumerateArray())
                        {
                            passed.Add(ParseSecurityCheck(check, "low"));
                        }
                    }

                    if (resultsObj.TryGetProperty("failed_checks", out var failedChecks) &&
                        failedChecks.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var check in failedChecks.EnumerateArray())
                        {
                            var severity = DetermineCheckovSeverity(check);
                            failed.Add(ParseSecurityCheck(check, severity));
                        }
                    }
                }
            }
        }
        catch (FileNotFoundException)
        {
            // Checkov not installed — gracefully return empty results
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // ENOENT — checkov not found on PATH
        }

        return new SecurityScanResult(passed, failed);
    }

    private static SecurityCheck ParseSecurityCheck(JsonElement check, string defaultSeverity)
    {
        var checkId = check.TryGetProperty("check_id", out var id)
            ? id.GetString() ?? string.Empty
            : string.Empty;

        var resource = check.TryGetProperty("resource", out var res)
            ? res.GetString() ?? string.Empty
            : string.Empty;

        var description = check.TryGetProperty("check_result", out var checkResult) &&
                          checkResult.TryGetProperty("name", out var name)
            ? name.GetString() ?? string.Empty
            : check.TryGetProperty("name", out var nameAlt)
                ? nameAlt.GetString() ?? string.Empty
                : string.Empty;

        var severity = check.TryGetProperty("severity", out var sev) && sev.ValueKind == JsonValueKind.String
            ? sev.GetString() ?? defaultSeverity
            : defaultSeverity;

        return new SecurityCheck(checkId, resource, description, severity);
    }

    private static string DetermineCheckovSeverity(JsonElement check)
    {
        if (check.TryGetProperty("severity", out var sev) && sev.ValueKind == JsonValueKind.String)
            return sev.GetString() ?? "medium";

        // Default severity for failed checks without explicit severity
        return "medium";
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName, string arguments, string workingDir, CancellationToken ct)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        await process.WaitForExitAsync(ct);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        return (process.ExitCode, stdout, stderr);
    }
}
