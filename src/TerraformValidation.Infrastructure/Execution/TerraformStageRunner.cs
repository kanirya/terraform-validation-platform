using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>
/// Runs Terraform stages in one working directory with one environment, writing scrubbed entries to
/// the run log. Used by the local engine, apply/destroy and the AI agent so they behave the same way.
/// </summary>
public sealed class TerraformStageRunner
{
    private const int MaxLoggedChars = 256 * 1024;

    private readonly string _terraformPath;
    private readonly string _workingDir;
    private readonly ExecutionEnvironment _env;
    private readonly List<ExecutionLogEntry> _logs;
    private readonly Guid _correlationId;
    private readonly string? _trackingKey;
    private readonly ILogger _logger;

    public TerraformStageRunner(
        string terraformPath, string workingDir, ExecutionEnvironment env, List<ExecutionLogEntry> logs,
        Guid correlationId, string? trackingKey, ILogger logger)
    {
        _terraformPath = terraformPath;
        _workingDir = workingDir;
        _env = env;
        _logs = logs;
        _correlationId = correlationId;
        _trackingKey = trackingKey;
        _logger = logger;
    }

    public OutputScrubber Scrubber => _env.Scrubber;

    public void Log(string stage, string message, string level = "Information")
    {
        var scrubbed = _env.Scrubber.Scrub(message);
        if (scrubbed.Length > MaxLoggedChars)
            scrubbed = scrubbed[..MaxLoggedChars] + "\n[log entry truncated]";
        _logs.Add(new ExecutionLogEntry(stage, DateTime.UtcNow, scrubbed, level, _correlationId));
        var preview = scrubbed.Length > 300 ? scrubbed[..300] : scrubbed;
        if (level == "Error") _logger.LogError("[{Stage}] {Message}", stage, preview);
        else _logger.LogDebug("[{Stage}] {Message}", stage, preview);
    }

    /// <summary>
    /// Runs <c>terraform {args}</c>. When <paramref name="retry"/> lists the stage, transient failures
    /// (network errors, registry outages) are retried with exponential backoff (Requirement 19.1).
    /// </summary>
    public async Task<ProcessRunResult> RunAsync(
        string stage, IReadOnlyList<string> args, int timeoutMs, CancellationToken ct,
        bool logStdout = true, RetryConfig? retry = null)
    {
        Log(stage, "$ terraform " + string.Join(' ', args.Select(Quote)));
        var maxAttempts = retry is not null && retry.RetryableStages.Contains(stage, StringComparer.OrdinalIgnoreCase)
            ? Math.Max(1, retry.MaxAttempts)
            : 1;

        ProcessRunResult result = null!;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            result = await TerraformProcessRunner.RunAsync(
                _terraformPath, args, _workingDir, _env.Variables, _env.RemovedVariables,
                timeoutMs, _trackingKey, ct: ct);

            if (result.Succeeded || result.TimedOut || result.Cancelled ||
                attempt == maxAttempts || !TerraformCli.IsTransientError(result.Stderr))
                break;

            var delay = TimeSpan.FromMilliseconds(Math.Max(0, retry!.BackoffMs) * Math.Pow(2, attempt - 1));
            Log(stage, $"Transient error (attempt {attempt}/{maxAttempts}); retrying in {delay.TotalSeconds:0}s", "Warning");
            await Task.Delay(delay, ct);
        }

        if (logStdout && !string.IsNullOrWhiteSpace(result.Stdout))
            Log(stage, result.Stdout);
        if (!string.IsNullOrWhiteSpace(result.Stderr))
            Log(stage, result.Stderr, result.Succeeded ? "Warning" : "Error");
        Log(stage, result.Succeeded
            ? $"{stage} completed ({result.DurationMs} ms)"
            : $"{stage} failed (exit code {result.ExitCode})", result.Succeeded ? "Information" : "Error");
        return result;
    }

    private static string Quote(string arg) => arg.Contains(' ') ? $"\"{arg}\"" : arg;
}
