using System.ComponentModel;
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
/// Runs Terraform directly on the host (development only; no container sandbox).
/// <list type="bullet">
/// <item>Works in a private copy of the configuration, never in the user's own folder.</item>
/// <item>Uses the run's resolved variables (variable sets + workspace variables).</item>
/// <item>Saves the plan per run so a later apply applies exactly the reviewed plan.</item>
/// <item>Local-apply runs are redirected to LocalStack and applied automatically (Requirement 4.3),
/// in a separate working copy so emulator state never mixes with real AWS state.</item>
/// <item>Secrets are scrubbed from every log line.</item>
/// </list>
/// </summary>
public class LocalExecutionEngine : IExecutionEngine
{
    private readonly ILogger<LocalExecutionEngine> _logger;
    private readonly FeatureFlagsConfig _featureFlags;
    private readonly LocalStackConfig _localStackConfig;
    private readonly ExecutionConfig _executionConfig;
    private readonly PlatformDbContext _db;
    private readonly IVariableMerger _variableMerger;

    public LocalExecutionEngine(
        ILogger<LocalExecutionEngine> logger,
        IOptions<FeatureFlagsConfig> featureFlags,
        IOptions<LocalStackConfig> localStackConfig,
        IOptions<ExecutionConfig> executionConfig,
        PlatformDbContext db,
        IVariableMerger variableMerger)
    {
        _logger = logger;
        _featureFlags = featureFlags.Value;
        _localStackConfig = localStackConfig.Value;
        _executionConfig = executionConfig.Value;
        _db = db;
        _variableMerger = variableMerger;
    }

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var logs = new List<ExecutionLogEntry>();

        if (!Directory.Exists(request.SourceDir))
        {
            logs.Add(new ExecutionLogEntry("validation", DateTime.UtcNow, $"Terraform directory not found: {request.SourceDir}", "Error", request.CorrelationId));
            return Fail(request, logs, stopwatch, "SOURCE_DIR_NOT_FOUND", $"Terraform directory not found: {request.SourceDir}", "validation");
        }

        if (request.Mode == ExecutionMode.LocalApply && !_featureFlags.EnableLocalstack)
        {
            return Fail(request, logs, stopwatch, "LOCAL_APPLY_DISABLED",
                "Local-apply mode requires the enable_localstack feature flag.", "validation");
        }

        var localStack = request.Mode == ExecutionMode.LocalApply;
        ExecutionEnvironment? env = null;
        try
        {
            var workspace = await ExecutionVariableResolver.FindWorkspaceAsync(_db, request.WorkspaceId, request.SourceDir, ct);
            var variables = request.Variables ?? await ExecutionVariableResolver.ResolveAsync(_variableMerger, workspace, ct);

            var root = TerraformWorkingDirectory.Root(_executionConfig);
            var workingDir = TerraformWorkingDirectory.PathFor(root, workspace?.Id ?? request.WorkspaceId, request.RunId, localStack);
            var prepareLog = TerraformWorkingDirectory.Prepare(request.SourceDir, workingDir, localStack, _localStackConfig);

            env = ExecutionEnvironmentBuilder.Build(variables, request.Mode, _featureFlags, _localStackConfig, request.RunId.ToString("N"));
            // The local engine never initialises remote backends; state stays in the working copy.
            env.Variables["TF_CLI_ARGS_init"] = "-backend=false";

            var runner = new TerraformStageRunner(_executionConfig.TerraformPath, workingDir, env, logs,
                request.CorrelationId, request.RunId.ToString(), _logger);

            runner.Log("init", $"Working copy: {workingDir}");
            if (workspace is not null) runner.Log("init", $"Workspace: {workspace.Name} ({workspace.Id})");
            foreach (var line in prepareLog) runner.Log("init", line);
            foreach (var line in env.LogLines) runner.Log("init", line);
            if (variables.Terraform.Count + variables.Environment.Count == 0)
                runner.Log("init", "No workspace variables are set. Add AWS credentials and Terraform variables on the Variables tab.", "Warning");

            var planFile = TerraformWorkingDirectory.PlanFileName(request.RunId);
            var varFile = TerraformCli.ResolveVarFile(request.TfvarsFilePath, request.SourceDir, workingDir);
            if (request.TfvarsFilePath is not null && varFile is null)
                return Fail(request, logs, stopwatch, "TFVARS_NOT_FOUND",
                    $"Variable file '{request.TfvarsFilePath}' was not found inside the workspace directory.", "validation");

            var stages = new List<(string Stage, string[] Args, bool LogStdout)>
            {
                ("init", new[] { "init", "-input=false", "-no-color" }, true),
                ("validate", new[] { "validate", "-no-color" }, true),
            };
            if (request.RefreshFirst)
                stages.Add(("refresh", new[] { "apply", "-refresh-only", "-auto-approve", "-input=false", "-no-color" }, true));
            var planArgs = new List<string> { "plan", "-input=false", "-no-color", $"-out={planFile}" };
            if (varFile is not null) planArgs.Add($"-var-file={varFile}");
            stages.Add(("plan", planArgs.ToArray(), true));
            // show -json prints the unmasked plan: never write it to the run log.
            stages.Add(("show", new[] { "show", "-json", planFile }, false));

            string? planJson = null;
            foreach (var (stage, args, logStdout) in stages)
            {
                var result = await runner.RunAsync(stage, args, request.TimeoutMs, ct, logStdout, request.RetryConfig);
                if (result.TimedOut)
                    return TimedOut(request, logs, stopwatch, stage);
                if (result.Cancelled)
                    return Fail(request, logs, stopwatch, "CANCELLED", "The run was cancelled.", stage);
                if (!result.Succeeded)
                {
                    var message = env.Scrubber.Scrub(string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr).Trim();
                    return Fail(request, logs, stopwatch, TerraformCli.ClassifyCliError(result.Stderr), message, stage);
                }
                if (stage == "show") planJson = result.Stdout;
            }

            PlanArtifactData? planArtifact = null;
            if (planJson is not null)
            {
                try
                {
                    using var _ = JsonDocument.Parse(planJson);
                    planArtifact = new PlanArtifactData(Guid.NewGuid(), "postgres", null, null,
                        System.Text.Encoding.UTF8.GetByteCount(planJson));
                }
                catch (JsonException ex)
                {
                    runner.Log("show", $"Failed to parse plan JSON: {ex.Message}", "Warning");
                }
            }

            var versionRun = await TerraformProcessRunner.RunAsync(_executionConfig.TerraformPath, new[] { "version", "-json" },
                workingDir, env.Variables, env.RemovedVariables, 30_000, ct: ct);
            var (tfVersion, providers) = TerraformCli.ParseVersionJson(versionRun.Stdout);

            ApplyOutcome? apply = null;
            if (localStack)
            {
                var applyRun = await runner.RunAsync("apply", new[] { "apply", "-input=false", "-no-color", "-auto-approve", planFile },
                    _executionConfig.ApplyTimeoutMs, ct);
                var output = env.Scrubber.Scrub(applyRun.Stdout + (applyRun.Stderr.Length > 0 ? "\n--- STDERR ---\n" + applyRun.Stderr : ""));
                apply = new ApplyOutcome(applyRun.Succeeded, output,
                    applyRun.Succeeded ? null : env.Scrubber.Scrub(string.IsNullOrWhiteSpace(applyRun.Stderr) ? applyRun.Stdout : applyRun.Stderr).Trim());
                TryDelete(Path.Combine(workingDir, planFile)); // a saved plan cannot be applied twice
            }

            stopwatch.Stop();
            runner.Log("complete", $"Execution completed in {stopwatch.ElapsedMilliseconds} ms");

            return new ExecutionResult(
                RunId: request.RunId,
                Status: ExecutionStatus.Success,
                PlanArtifact: planArtifact,
                Logs: logs,
                Error: null,
                DurationMs: (int)stopwatch.ElapsedMilliseconds,
                TerraformVersion: tfVersion ?? "local",
                ProviderVersions: providers,
                PlanJson: planJson,
                Apply: apply);
        }
        catch (Win32Exception)
        {
            return Fail(request, logs, stopwatch, "TERRAFORM_NOT_FOUND",
                $"The Terraform CLI ('{_executionConfig.TerraformPath}') was not found. Install Terraform or set Platform:Execution:TerraformPath.", "init");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Fail(request, logs, stopwatch, "CANCELLED", "The run was cancelled.", null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Execution failed for run {RunId}", request.RunId);
            var message = env?.Scrubber.Scrub(ex.Message) ?? ex.Message;
            return Fail(request, logs, stopwatch, "INTERNAL_ERROR", message, null);
        }
        finally
        {
            env?.Dispose();
        }
    }

    public Task CancelExecutionAsync(string runId, CancellationToken ct = default)
    {
        var killed = TerraformProcessRunner.KillTracked(runId);
        if (killed > 0)
            _logger.LogInformation("Cancelled run {RunId}: stopped {Count} Terraform process(es)", runId, killed);
        return Task.CompletedTask;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    private static ExecutionResult TimedOut(ExecutionRequest request, List<ExecutionLogEntry> logs, Stopwatch sw, string stage)
    {
        sw.Stop();
        return new ExecutionResult(request.RunId, ExecutionStatus.TimedOut, null, logs,
            new ExecutionError("TIMEOUT", $"Execution timed out during {stage}", stage, null),
            (int)sw.ElapsedMilliseconds, null, null);
    }

    private static ExecutionResult Fail(ExecutionRequest request, List<ExecutionLogEntry> logs,
        Stopwatch sw, string code, string message, string? stage)
    {
        sw.Stop();
        return new ExecutionResult(request.RunId, ExecutionStatus.Failed, null, logs,
            new ExecutionError(code, message, stage, null), (int)sw.ElapsedMilliseconds, null, null);
    }
}
