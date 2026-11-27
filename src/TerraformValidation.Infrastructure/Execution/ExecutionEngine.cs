using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>
/// Runs each execution inside an ephemeral Docker container (Requirements 2, 24, 39).
/// The configuration is copied to a private working directory that is bind-mounted into the runner,
/// the runner receives temporary STS credentials plus the run's Terraform variables, and the
/// container is always removed afterwards.
/// </summary>
public class ExecutionEngine : IExecutionEngine
{
    private const string ContainerWorkspace = "/workspace";

    private readonly IDockerManager _dockerManager;
    private readonly ICredentialManager _credentialManager;
    private readonly ILogger<ExecutionEngine> _logger;
    private readonly ExecutionConfig _executionConfig;
    private readonly FeatureFlagsConfig _featureFlags;
    private readonly LocalStackConfig _localStackConfig;
    private readonly PlatformDbContext? _db;
    private readonly IVariableMerger? _variableMerger;
    private static readonly ConcurrentDictionary<string, (IDockerManager Manager, RunnerInstance Runner)> ActiveRunners = new();

    public ExecutionEngine(
        IDockerManager dockerManager,
        ICredentialManager credentialManager,
        ILogger<ExecutionEngine> logger,
        IOptions<ExecutionConfig>? executionConfig = null,
        IOptions<FeatureFlagsConfig>? featureFlags = null,
        IOptions<LocalStackConfig>? localStackConfig = null,
        PlatformDbContext? db = null,
        IVariableMerger? variableMerger = null)
    {
        _dockerManager = dockerManager;
        _credentialManager = credentialManager;
        _logger = logger;
        _executionConfig = executionConfig?.Value ?? new ExecutionConfig();
        _featureFlags = featureFlags?.Value ?? new FeatureFlagsConfig();
        _localStackConfig = localStackConfig?.Value ?? new LocalStackConfig();
        _db = db;
        _variableMerger = variableMerger;
    }

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var logs = new List<ExecutionLogEntry>();
        var runIdStr = request.RunId.ToString();
        RunnerInstance? runner = null;
        string? sessionName = null;
        ExecutionEnvironment? env = null;
        var scrubber = OutputScrubber.None;

        void Log(string stage, string message, string level = "Information")
        {
            logs.Add(new ExecutionLogEntry(stage, DateTime.UtcNow, scrubber.Scrub(message), level, request.CorrelationId));
            _logger.LogDebug("[{Stage}] {Message}", stage, message.Length > 300 ? message[..300] : message);
        }

        try
        {
            if (!Directory.Exists(request.SourceDir))
                return Fail(request, logs, stopwatch, "SOURCE_DIR_NOT_FOUND", $"Terraform directory not found: {request.SourceDir}", "validation");
            if (request.Mode == ExecutionMode.LocalApply)
                return Fail(request, logs, stopwatch, "LOCAL_APPLY_UNSUPPORTED",
                    "Local-apply (LocalStack) runs use the local engine; the Docker runner supports plan-only runs.", "validation");

            // Variables: the run's merged variables, or the workspace's when the caller did not resolve them.
            var variables = request.Variables;
            if (variables is null && _db is not null && _variableMerger is not null)
            {
                var workspace = await ExecutionVariableResolver.FindWorkspaceAsync(_db, request.WorkspaceId, request.SourceDir, ct);
                variables = await ExecutionVariableResolver.ResolveAsync(_variableMerger, workspace, ct);
            }
            variables ??= ExecutionVariables.Empty;

            // Private working copy on the host, mounted into the runner.
            var root = TerraformWorkingDirectory.Root(_executionConfig);
            var workingDir = TerraformWorkingDirectory.PathFor(root, request.WorkspaceId, request.RunId, localStack: false);
            foreach (var line in TerraformWorkingDirectory.Prepare(request.SourceDir, workingDir, false, null))
                Log("init", line);

            var varFile = TerraformCli.ResolveVarFile(request.TfvarsFilePath, request.SourceDir, workingDir);
            if (request.TfvarsFilePath is not null && varFile is null)
                return Fail(request, logs, stopwatch, "TFVARS_NOT_FOUND",
                    $"Variable file '{request.TfvarsFilePath}' was not found inside the workspace directory.", "validation");

            // Temporary credentials scoped to the environment and this run (Requirement 24).
            Log("init", $"Assuming IAM role for environment {request.Environment.Value}");
            var credentials = await _credentialManager.AssumeRoleAsync(request.Environment, runIdStr, ct);
            sessionName = credentials.SessionName;

            env = ExecutionEnvironmentBuilder.Build(variables, request.Mode, _featureFlags, _localStackConfig, request.RunId.ToString("N"));
            var containerEnv = new Dictionary<string, string>(env.Variables);
            // Host paths mean nothing inside the container.
            containerEnv.Remove("AWS_CONFIG_FILE");
            containerEnv.Remove("AWS_SHARED_CREDENTIALS_FILE");
            containerEnv["AWS_ACCESS_KEY_ID"] = credentials.AccessKeyId;
            containerEnv["AWS_SECRET_ACCESS_KEY"] = credentials.SecretAccessKey;
            containerEnv["AWS_SESSION_TOKEN"] = credentials.SessionToken;
            scrubber = new OutputScrubber(
                variables.SensitiveKeys.SelectMany(k => new[] { variables.Environment.GetValueOrDefault(k), variables.Terraform.GetValueOrDefault(k) })
                    .Concat(new[] { credentials.AccessKeyId, credentials.SecretAccessKey, credentials.SessionToken }));
            // The runner always uses the temporary STS credentials, whatever the workspace variables contain.
            foreach (var line in env.LogLines.Where(l => !l.StartsWith("No AWS credentials") && !l.StartsWith("Using the AWS credentials")))
                Log("init", line);
            Log("init", $"Using temporary credentials for {credentials.SessionName} (expire {credentials.Expiration:u})");

            var version = string.IsNullOrWhiteSpace(request.TerraformVersion) || request.TerraformVersion == "latest"
                ? _executionConfig.DefaultTerraformVersion
                : request.TerraformVersion;
            var runnerConfig = new RunnerConfig(
                Image: $"{_executionConfig.RunnerImage}:{version}",
                EnvironmentVariables: containerEnv,
                Volumes: new List<VolumeMount> { new(workingDir, ContainerWorkspace, false) },
                NetworkMode: "bridge",
                MemoryLimit: "2g",
                CpuLimit: "1.0");

            Log("init", $"Creating runner container ({runnerConfig.Image})");
            runner = await _dockerManager.CreateRunnerAsync(runnerConfig, ct);
            ActiveRunners[runIdStr] = (_dockerManager, runner);

            var planFile = TerraformWorkingDirectory.PlanFileName(request.RunId);
            var planArgs = new List<string> { "terraform", "plan", "-input=false", "-no-color", $"-out={planFile}" };
            if (varFile is not null) planArgs.Add($"-var-file={varFile.Replace('\\', '/')}");
            var stages = new List<(string Stage, List<string> Args, bool LogStdout)>
            {
                ("init", new() { "terraform", "init", "-input=false", "-no-color" }, true),
                ("validate", new() { "terraform", "validate", "-no-color" }, true),
                ("plan", planArgs, true),
                ("show", new() { "terraform", "show", "-json", planFile }, false),
            };

            string? planJson = null;
            Dictionary<string, string>? providerVersions = null;
            foreach (var (stage, args, logStdout) in stages)
            {
                Log(stage, "$ " + string.Join(' ', args));
                CommandResult result;
                try
                {
                    result = await RunWithRetryAsync(runner, stage, args, request, ct);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    Log(stage, $"Execution timed out during {stage}", "Error");
                    stopwatch.Stop();
                    return new ExecutionResult(request.RunId, ExecutionStatus.TimedOut, null, logs,
                        new ExecutionError("TIMEOUT", $"Execution timed out during {stage}", stage, null),
                        (int)stopwatch.ElapsedMilliseconds, version, providerVersions);
                }

                if (logStdout && !string.IsNullOrWhiteSpace(result.Stdout)) Log(stage, result.Stdout);
                if (!string.IsNullOrWhiteSpace(result.Stderr)) Log(stage, result.Stderr, result.ExitCode == 0 ? "Warning" : "Error");

                if (result.ExitCode != 0)
                {
                    stopwatch.Stop();
                    var message = scrubber.Scrub(string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr).Trim();
                    return new ExecutionResult(request.RunId, ExecutionStatus.Failed, null, logs,
                        new ExecutionError(TerraformCli.ClassifyCliError(result.Stderr), message, stage, null),
                        (int)stopwatch.ElapsedMilliseconds, version, providerVersions);
                }
                if (stage == "show") planJson = result.Stdout;
            }

            var versionResult = await _dockerManager.ExecuteArgsInRunnerAsync(runner, new[] { "terraform", "version", "-json" }, ContainerWorkspace, 30_000, ct);
            var (tfVersion, providers) = TerraformCli.ParseVersionJson(versionResult.Stdout);
            providerVersions = providers;

            stopwatch.Stop();
            Log("complete", $"Execution completed successfully in {stopwatch.ElapsedMilliseconds} ms");

            return new ExecutionResult(
                RunId: request.RunId,
                Status: ExecutionStatus.Success,
                PlanArtifact: planJson is null ? null : ParsePlanArtifact(planJson),
                Logs: logs,
                Error: null,
                DurationMs: (int)stopwatch.ElapsedMilliseconds,
                TerraformVersion: tfVersion ?? version,
                ProviderVersions: providerVersions,
                PlanJson: planJson);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Fail(request, logs, stopwatch, "CANCELLED", "The run was cancelled.", null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Execution failed for run {RunId}", request.RunId);
            Log("execution", ex.Message, "Error");
            return Fail(request, logs, stopwatch, "INTERNAL_ERROR", scrubber.Scrub(ex.Message), null);
        }
        finally
        {
            ActiveRunners.TryRemove(runIdStr, out _);
            if (runner is not null)
            {
                try { await _dockerManager.DestroyRunnerAsync(runner, CancellationToken.None); }
                catch (Exception ex) { _logger.LogWarning(ex, "Failed to destroy runner for run {RunId}", request.RunId); }
            }
            if (sessionName is not null)
            {
                try { await _credentialManager.RevokeCredentialsAsync(sessionName, CancellationToken.None); }
                catch (Exception ex) { _logger.LogWarning(ex, "Failed to revoke credentials for run {RunId}", request.RunId); }
            }
            env?.Dispose();
        }
    }

    public async Task CancelExecutionAsync(string runId, CancellationToken ct = default)
    {
        if (ActiveRunners.TryRemove(runId, out var active))
        {
            _logger.LogInformation("Cancelling execution for run {RunId}", runId);
            await active.Manager.DestroyRunnerAsync(active.Runner, ct);
        }
        else
        {
            _logger.LogWarning("No active runner found for run {RunId}", runId);
        }
    }

    private async Task<CommandResult> RunWithRetryAsync(RunnerInstance runner, string stage, List<string> args, ExecutionRequest request, CancellationToken ct)
    {
        var retry = request.RetryConfig;
        var maxAttempts = retry.RetryableStages.Contains(stage, StringComparer.OrdinalIgnoreCase) ? Math.Max(1, retry.MaxAttempts) : 1;
        CommandResult result = null!;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            result = await _dockerManager.ExecuteArgsInRunnerAsync(runner, args, ContainerWorkspace, request.TimeoutMs, ct);
            if (result.ExitCode == 0 || attempt == maxAttempts || !TerraformCli.IsTransientError(result.Stderr))
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, retry.BackoffMs) * Math.Pow(2, attempt - 1)), ct);
        }
        return result;
    }

    // Kept for existing callers and tests.
    internal static bool IsTransientError(string stderr) => TerraformCli.IsTransientError(stderr);
    internal static string ClassifyCliError(string stderr) => TerraformCli.ClassifyCliError(stderr);

    private static PlanArtifactData? ParsePlanArtifact(string showJsonOutput)
    {
        try
        {
            using var _ = JsonDocument.Parse(showJsonOutput);
            return new PlanArtifactData(Guid.NewGuid(), "postgres", null, null,
                System.Text.Encoding.UTF8.GetByteCount(showJsonOutput));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ExecutionResult Fail(ExecutionRequest request, List<ExecutionLogEntry> logs, Stopwatch sw, string code, string message, string? stage)
    {
        sw.Stop();
        return new ExecutionResult(request.RunId, ExecutionStatus.Failed, null, logs,
            new ExecutionError(code, message, stage, null), (int)sw.ElapsedMilliseconds, null, null);
    }
}
