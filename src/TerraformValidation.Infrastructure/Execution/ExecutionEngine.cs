using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Services;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Execution;

public class ExecutionEngine : IExecutionEngine
{
    private readonly IDockerManager _dockerManager;
    private readonly ICredentialManager _credentialManager;
    private readonly ILogger<ExecutionEngine> _logger;
    private readonly ConcurrentDictionary<string, RunnerInstance> _activeRunners = new();

    public ExecutionEngine(
        IDockerManager dockerManager,
        ICredentialManager credentialManager,
        ILogger<ExecutionEngine> logger)
    {
        _dockerManager = dockerManager;
        _credentialManager = credentialManager;
        _logger = logger;
    }

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var logs = new List<ExecutionLogEntry>();
        var runIdStr = request.RunId.ToString();
        TemporaryCredentials? credentials = null;
        RunnerInstance? runner = null;
        string? sessionName = null;

        try
        {
            // Pre-run validation: verify source directory exists
            if (!Directory.Exists(request.SourceDir))
            {
                Log(logs, "validation", request.CorrelationId, "Terraform directory not found: {Dir}", request.SourceDir, "Error");
                stopwatch.Stop();
                return new ExecutionResult(
                    RunId: request.RunId,
                    Status: ExecutionStatus.Failed,
                    PlanArtifact: null,
                    Logs: logs,
                    Error: new ExecutionError("SOURCE_DIR_NOT_FOUND", $"Terraform directory not found: {request.SourceDir}", "validation", null),
                    DurationMs: (int)stopwatch.ElapsedMilliseconds,
                    TerraformVersion: null,
                    ProviderVersions: null);
            }

            // Pre-run validation: verify tfvars file exists if specified
            if (request.TfvarsFilePath is not null && !File.Exists(request.TfvarsFilePath))
            {
                Log(logs, "validation", request.CorrelationId, "Tfvars file not found: {File}", request.TfvarsFilePath, "Error");
                stopwatch.Stop();
                return new ExecutionResult(
                    RunId: request.RunId,
                    Status: ExecutionStatus.Failed,
                    PlanArtifact: null,
                    Logs: logs,
                    Error: new ExecutionError("TFVARS_NOT_FOUND", $"Tfvars file not found: {request.TfvarsFilePath}", "validation", null),
                    DurationMs: (int)stopwatch.ElapsedMilliseconds,
                    TerraformVersion: null,
                    ProviderVersions: null);
            }

            // Validate TfvarsFilePath against command injection
            if (request.TfvarsFilePath is not null &&
                !System.Text.RegularExpressions.Regex.IsMatch(request.TfvarsFilePath, @"^[\w\-./\\]+$"))
            {
                throw new InvalidOperationException("TfvarsFilePath contains invalid characters");
            }

            // Assume role to get temporary AWS credentials
            Log(logs, "init", request.CorrelationId, "Assuming IAM role for environment {Env}", request.Environment.Value);
            credentials = await _credentialManager.AssumeRoleAsync(request.Environment, runIdStr, ct);
            sessionName = credentials.SessionName;

            // Create runner config with terraform image, AWS creds, and source volume
            var envVars = new Dictionary<string, string>
            {
                ["AWS_ACCESS_KEY_ID"] = credentials.AccessKeyId,
                ["AWS_SECRET_ACCESS_KEY"] = credentials.SecretAccessKey,
                ["AWS_SESSION_TOKEN"] = credentials.SessionToken,
                ["TF_IN_AUTOMATION"] = "true"
            };

            var volumes = new List<VolumeMount>
            {
                new(request.SourceDir, "/workspace", false)
            };

            var runnerConfig = new RunnerConfig(
                Image: $"hashicorp/terraform:{request.TerraformVersion}",
                EnvironmentVariables: envVars,
                Volumes: volumes,
                NetworkMode: "bridge",
                MemoryLimit: "2g",
                CpuLimit: "1.0");

            Log(logs, "init", request.CorrelationId, "Creating runner container");
            runner = await _dockerManager.CreateRunnerAsync(runnerConfig, ct);
            _activeRunners[runIdStr] = runner;

            // Execute terraform commands sequentially
            var stages = BuildCommandStages(request.Mode, request.TfvarsFilePath);

            string? planShowJson = null;
            string? terraformVersion = null;
            Dictionary<string, string>? providerVersions = null;

            foreach (var (stage, command) in stages)
            {
                Log(logs, stage, request.CorrelationId, "Executing: {Command}", command);

                CommandResult result;
                try
                {
                    if (IsRetryableStage(stage, request.RetryConfig))
                    {
                        result = await RetryHelper.WithRetryAsync(
                            () => _dockerManager.ExecuteInRunnerAsync(runner, $"cd /workspace && {command}", request.TimeoutMs, ct),
                            request.RetryConfig.MaxAttempts,
                            request.RetryConfig.BackoffMs,
                            stage,
                            request.CorrelationId,
                            _logger,
                            ct);
                    }
                    else
                    {
                        result = await _dockerManager.ExecuteInRunnerAsync(runner, $"cd /workspace && {command}", request.TimeoutMs, ct);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Timeout occurred
                    Log(logs, stage, request.CorrelationId, "Execution timed out during {Stage}", stage);
                    stopwatch.Stop();
                    return new ExecutionResult(
                        RunId: request.RunId,
                        Status: ExecutionStatus.TimedOut,
                        PlanArtifact: null,
                        Logs: logs,
                        Error: new ExecutionError("TIMEOUT", $"Execution timed out during {stage}", stage, null),
                        DurationMs: (int)stopwatch.ElapsedMilliseconds,
                        TerraformVersion: terraformVersion,
                        ProviderVersions: providerVersions);
                }

                if (!string.IsNullOrWhiteSpace(result.Stdout))
                    Log(logs, stage, request.CorrelationId, result.Stdout);
                if (!string.IsNullOrWhiteSpace(result.Stderr))
                    Log(logs, stage, request.CorrelationId, result.Stderr, "Warning");

                // Capture version info from init output
                if (stage == "init" && result.ExitCode == 0)
                {
                    terraformVersion = request.TerraformVersion;
                    providerVersions = ParseProviderVersions(result.Stdout);
                }

                // Capture show -json output
                if (stage == "show" && result.ExitCode == 0)
                {
                    planShowJson = result.Stdout;
                }

                // Halt on non-zero exit code
                if (result.ExitCode != 0)
                {
                    var errorCode = ClassifyCliError(result.Stderr);
                    Log(logs, stage, request.CorrelationId, "Command failed with exit code {ExitCode}", result.ExitCode.ToString(), "Error");
                    stopwatch.Stop();
                    return new ExecutionResult(
                        RunId: request.RunId,
                        Status: ExecutionStatus.Failed,
                        PlanArtifact: null,
                        Logs: logs,
                        Error: new ExecutionError(errorCode, result.Stderr.Trim(), stage, null),
                        DurationMs: (int)stopwatch.ElapsedMilliseconds,
                        TerraformVersion: terraformVersion,
                        ProviderVersions: providerVersions);
                }
            }

            // Parse plan artifact from show -json output
            PlanArtifactData? planArtifact = null;
            if (planShowJson is not null)
            {
                planArtifact = ParsePlanArtifact(request.RunId, planShowJson);
            }

            stopwatch.Stop();
            Log(logs, "complete", request.CorrelationId, "Execution completed successfully in {Duration}ms", stopwatch.ElapsedMilliseconds.ToString());

            return new ExecutionResult(
                RunId: request.RunId,
                Status: ExecutionStatus.Success,
                PlanArtifact: planArtifact,
                Logs: logs,
                Error: null,
                DurationMs: (int)stopwatch.ElapsedMilliseconds,
                TerraformVersion: terraformVersion,
                ProviderVersions: providerVersions);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            stopwatch.Stop();
            Log(logs, "execution", request.CorrelationId, "Execution timed out", level: "Error");
            return new ExecutionResult(
                RunId: request.RunId,
                Status: ExecutionStatus.TimedOut,
                PlanArtifact: null,
                Logs: logs,
                Error: new ExecutionError("TIMEOUT", "Execution timed out", null, null),
                DurationMs: (int)stopwatch.ElapsedMilliseconds,
                TerraformVersion: null,
                ProviderVersions: null);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Execution failed for run {RunId}", request.RunId);
            Log(logs, "execution", request.CorrelationId, ex.Message, "Error");
            return new ExecutionResult(
                RunId: request.RunId,
                Status: ExecutionStatus.Failed,
                PlanArtifact: null,
                Logs: logs,
                Error: new ExecutionError("INTERNAL_ERROR", ex.Message, null, ex.StackTrace),
                DurationMs: (int)stopwatch.ElapsedMilliseconds,
                TerraformVersion: null,
                ProviderVersions: null);
        }
        finally
        {
            // Cleanup: destroy runner and revoke credentials
            _activeRunners.TryRemove(runIdStr, out _);

            if (runner is not null)
            {
                try
                {
                    await _dockerManager.DestroyRunnerAsync(runner, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to destroy runner for run {RunId}", request.RunId);
                }
            }

            if (sessionName is not null)
            {
                try
                {
                    await _credentialManager.RevokeCredentialsAsync(sessionName, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to revoke credentials for run {RunId}", request.RunId);
                }
            }
        }
    }

    public async Task CancelExecutionAsync(string runId, CancellationToken ct = default)
    {
        if (_activeRunners.TryRemove(runId, out var runner))
        {
            _logger.LogInformation("Cancelling execution for run {RunId}", runId);
            await _dockerManager.DestroyRunnerAsync(runner, ct);
        }
        else
        {
            _logger.LogWarning("No active runner found for run {RunId}", runId);
        }
    }

    private static List<(string Stage, string Command)> BuildCommandStages(ExecutionMode mode, string? tfvarsFilePath = null)
    {
        var planCommand = tfvarsFilePath is not null
            ? $"terraform plan -var-file={tfvarsFilePath} -out=tfplan -no-color"
            : "terraform plan -out=tfplan -no-color";

        var stages = new List<(string Stage, string Command)>
        {
            ("init", "terraform init -no-color"),
            ("validate", "terraform validate -no-color"),
            ("plan", planCommand),
            ("show", "terraform show -json tfplan")
        };

        // NEVER construct apply when mode is PlanOnly
        if (mode == ExecutionMode.LocalApply)
        {
            stages.Add(("apply", "terraform apply -auto-approve -no-color"));
        }

        return stages;
    }

    private static bool IsRetryableStage(string stage, RetryConfig retryConfig)
    {
        return retryConfig.RetryableStages.Contains(stage, StringComparer.OrdinalIgnoreCase);
    }

    internal static bool IsTransientError(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
            return false;

        var lower = stderr.ToLowerInvariant();
        return lower.Contains("network")
            || lower.Contains("timeout")
            || lower.Contains("connection reset")
            || lower.Contains("connection refused")
            || lower.Contains("tls handshake")
            || lower.Contains("dial tcp")
            || lower.Contains("i/o timeout")
            || lower.Contains("temporary failure")
            || lower.Contains("service unavailable");
    }

    internal static string ClassifyCliError(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
            return "UNKNOWN_ERROR";

        var lower = stderr.ToLowerInvariant();

        if (lower.Contains("accessdenied") || lower.Contains("unauthorized") ||
            lower.Contains("not authorized") || lower.Contains("iam") ||
            lower.Contains("forbidden") || lower.Contains("security token"))
            return "IAM_PERMISSION_ERROR";

        if (lower.Contains("resource not found") || lower.Contains("no such resource") ||
            lower.Contains("invalid reference") || lower.Contains("reference to undeclared"))
            return "RESOURCE_REFERENCE_ERROR";

        if (lower.Contains("provider") && (lower.Contains("configuration") || lower.Contains("not available") ||
            lower.Contains("registry") || lower.Contains("authentication")))
            return "PROVIDER_CONFIG_ERROR";

        if (IsTransientError(stderr))
            return "TRANSIENT_ERROR";

        return "CLI_ERROR";
    }

    private static PlanArtifactData? ParsePlanArtifact(Guid runId, string showJsonOutput)
    {
        try
        {
            using var doc = JsonDocument.Parse(showJsonOutput);
            var sizeBytes = System.Text.Encoding.UTF8.GetByteCount(showJsonOutput);

            return new PlanArtifactData(
                ArtifactId: Guid.NewGuid(),
                StorageBackend: "postgres",
                S3Key: null,
                S3Bucket: null,
                SizeBytes: sizeBytes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> ParseProviderVersions(string stdout)
    {
        var versions = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(stdout))
            return versions;

        foreach (var line in stdout.Split('\n'))
        {
            var trimmed = line.Trim();
            // Match lines like "- Installing hashicorp/aws v5.0.0..."
            // or "- hashicorp/aws v5.0.0"
            if (trimmed.Contains("Installing") || trimmed.Contains("installed"))
            {
                var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    if (parts[i].Contains('/') && i + 1 < parts.Length && parts[i + 1].StartsWith('v'))
                    {
                        versions[parts[i].TrimEnd('.')] = parts[i + 1].TrimEnd('.', ',');
                        break;
                    }
                }
            }
        }

        return versions;
    }

    private void Log(List<ExecutionLogEntry> logs, string stage, Guid correlationId, string message, string level = "Information")
    {
        logs.Add(new ExecutionLogEntry(stage, DateTime.UtcNow, message, level, correlationId));
        _logger.LogDebug("[{Stage}] {Message}", stage, message);
    }

    private void Log(List<ExecutionLogEntry> logs, string stage, Guid correlationId, string template, string arg, string level = "Information")
    {
        var message = template.Replace("{" + template.Split('{', '}')[1] + "}", arg);
        logs.Add(new ExecutionLogEntry(stage, DateTime.UtcNow, message, level, correlationId));
        _logger.LogDebug("[{Stage}] {Message}", stage, message);
    }
}
