using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Execution;

namespace TerraformValidation.Infrastructure.Analysis;

/// <summary>
/// Runs TFLint and Checkov against a Terraform directory (Requirement 7).
/// A tool that is missing, times out or produces unreadable output is reported as a notice and the
/// result is never "clean", so a skipped scan cannot be mistaken for a passed one.
/// </summary>
public class StaticAnalyzer : IStaticAnalyzer
{
    private readonly StaticAnalysisConfig _config;

    public StaticAnalyzer(IOptions<StaticAnalysisConfig>? config = null)
    {
        _config = config?.Value ?? new StaticAnalysisConfig();
    }

    public async Task<StaticAnalysisResult> AnalyzeAsync(string sourceDir, CancellationToken ct = default)
    {
        var notices = new List<string>();
        if (!Directory.Exists(sourceDir))
        {
            notices.Add($"Static analysis skipped: directory not found ({sourceDir}).");
            return new StaticAnalysisResult(new LintResult(new(), new()), new SecurityScanResult(new(), new()), false, false, notices);
        }

        var tflint = await RunTflintAsync(sourceDir, notices, ct);
        var checkov = await RunCheckovAsync(sourceDir, notices, ct);

        var critical = new HashSet<string>(_config.CriticalCheckIds, StringComparer.OrdinalIgnoreCase);
        var hasCriticalFindings = checkov.Failed.Any(c =>
            c.Severity.Equals("critical", StringComparison.OrdinalIgnoreCase) ||
            c.Severity.Equals("high", StringComparison.OrdinalIgnoreCase) ||
            critical.Contains(c.CheckId));

        var clean = notices.Count == 0 && tflint.Errors.Count == 0 && checkov.Failed.Count == 0;
        return new StaticAnalysisResult(tflint, checkov, hasCriticalFindings, clean, notices);
    }

    private async Task<LintResult> RunTflintAsync(string sourceDir, List<string> notices, CancellationToken ct)
    {
        var errors = new List<LintIssue>();
        var warnings = new List<LintIssue>();

        var run = await TryRunAsync(_config.TflintPath, new[] { "--format=json", "--force" }, sourceDir, "tflint", notices, ct);
        if (run is null) return new LintResult(errors, warnings);

        if (string.IsNullOrWhiteSpace(run.Stdout))
        {
            if (run.ExitCode != 0)
                notices.Add($"tflint exited with code {run.ExitCode} and no output: {FirstLine(run.Stderr)}");
            return new LintResult(errors, warnings);
        }

        try
        {
            using var doc = JsonDocument.Parse(run.Stdout);
            var root = doc.RootElement;

            if (root.TryGetProperty("issues", out var issues) && issues.ValueKind == JsonValueKind.Array)
            {
                foreach (var issue in issues.EnumerateArray())
                {
                    var (file, line) = ReadRange(issue);
                    var description = issue.TryGetProperty("message", out var msg) ? msg.GetString() ?? "" : "";
                    if (issue.TryGetProperty("rule", out var rule) && rule.TryGetProperty("name", out var ruleName))
                        description = $"{ruleName.GetString()}: {description}";
                    var severity = (issue.TryGetProperty("rule", out var r2) && r2.TryGetProperty("severity", out var sev2)
                        ? sev2.GetString()
                        : issue.TryGetProperty("severity", out var sev) ? sev.GetString() : null) ?? "warning";

                    var lintIssue = new LintIssue(file, line, description, severity);
                    if (severity.Equals("error", StringComparison.OrdinalIgnoreCase)) errors.Add(lintIssue);
                    else warnings.Add(lintIssue);
                }
            }

            // Errors tflint hit while loading the configuration (for example invalid HCL).
            if (root.TryGetProperty("errors", out var loadErrors) && loadErrors.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in loadErrors.EnumerateArray())
                {
                    var (file, line) = ReadRange(e);
                    var message = e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : e.ToString();
                    errors.Add(new LintIssue(file, line, message, "error"));
                }
            }
        }
        catch (JsonException)
        {
            notices.Add($"tflint output could not be parsed: {FirstLine(run.Stdout)}");
        }

        return new LintResult(errors, warnings);
    }

    private async Task<SecurityScanResult> RunCheckovAsync(string sourceDir, List<string> notices, CancellationToken ct)
    {
        var passed = new List<SecurityCheck>();
        var failed = new List<SecurityCheck>();

        var args = new[] { "-d", sourceDir, "--framework", "terraform", "-o", "json", "--compact", "--skip-download" };
        var run = await TryRunAsync(_config.CheckovPath, args, sourceDir, "checkov", notices, ct);
        if (run is null) return new SecurityScanResult(passed, failed);

        if (string.IsNullOrWhiteSpace(run.Stdout))
        {
            if (run.ExitCode != 0)
                notices.Add($"checkov exited with code {run.ExitCode} and no output: {FirstLine(run.Stderr)}");
            return new SecurityScanResult(passed, failed);
        }

        try
        {
            using var doc = JsonDocument.Parse(run.Stdout);
            var root = doc.RootElement;
            var results = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : new List<JsonElement> { root };

            foreach (var result in results)
            {
                if (!result.TryGetProperty("results", out var resultsObj)) continue;
                if (resultsObj.TryGetProperty("passed_checks", out var passedChecks) && passedChecks.ValueKind == JsonValueKind.Array)
                    foreach (var check in passedChecks.EnumerateArray())
                        passed.Add(ParseSecurityCheck(check));
                if (resultsObj.TryGetProperty("failed_checks", out var failedChecks) && failedChecks.ValueKind == JsonValueKind.Array)
                    foreach (var check in failedChecks.EnumerateArray())
                        failed.Add(ParseSecurityCheck(check));
            }
        }
        catch (JsonException)
        {
            notices.Add($"checkov output could not be parsed: {FirstLine(run.Stdout)}");
        }

        return new SecurityScanResult(passed, failed);
    }

    private SecurityCheck ParseSecurityCheck(JsonElement check)
    {
        var checkId = check.TryGetProperty("check_id", out var id) ? id.GetString() ?? "" : "";
        var resource = check.TryGetProperty("resource", out var res) ? res.GetString() ?? "" : "";
        var description = check.TryGetProperty("check_name", out var name) ? name.GetString() ?? "" :
            check.TryGetProperty("name", out var alt) ? alt.GetString() ?? "" : "";

        string severity;
        if (check.TryGetProperty("severity", out var sev) && sev.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(sev.GetString()))
            severity = sev.GetString()!.ToLowerInvariant();
        else if (_config.CriticalCheckIds.Contains(checkId, StringComparer.OrdinalIgnoreCase))
            severity = "critical";
        else
            severity = "unknown"; // open-source Checkov does not report severities

        return new SecurityCheck(checkId, resource, description, severity);
    }

    /// <summary>Runs a tool; returns null (with a notice) when it is not installed or did not finish.</summary>
    private async Task<ProcessRunResult?> TryRunAsync(
        string fileName, IEnumerable<string> args, string workingDir, string toolName, List<string> notices, CancellationToken ct)
    {
        ProcessRunResult run;
        try
        {
            run = await TerraformProcessRunner.RunAsync(fileName, args, workingDir, timeoutMs: _config.TimeoutMs, ct: ct);
        }
        catch (Win32Exception)
        {
            var message = $"{toolName} is not installed (\"{fileName}\" was not found), so its checks were skipped.";
            if (_config.RequireTools) throw new InvalidOperationException(message);
            notices.Add(message);
            return null;
        }

        ct.ThrowIfCancellationRequested();
        if (run.TimedOut)
        {
            notices.Add($"{toolName} did not finish within {_config.TimeoutMs / 1000}s and was stopped.");
            return null;
        }
        return run;
    }

    private static (string File, int Line) ReadRange(JsonElement element)
    {
        if (!element.TryGetProperty("range", out var range)) return ("", 0);
        var file = range.TryGetProperty("filename", out var f) ? f.GetString() ?? "" : "";
        var line = range.TryGetProperty("start", out var start) && start.TryGetProperty("line", out var l) && l.TryGetInt32(out var n) ? n : 0;
        return (file, line);
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "(empty)";
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 200 ? line[..200] + "..." : line;
    }
}
