using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Execution;

public enum OperationStartStatus { Started, Blocked, NotFound, Conflict, Invalid }

public sealed record OperationStartResult(OperationStartStatus Status, string Message)
{
    public static OperationStartResult Started(string message) => new(OperationStartStatus.Started, message);
}

/// <summary>Live progress of a destroy, readable through the destroy-status endpoint.</summary>
public sealed record DestroyProgress(string Status, string Output, string? Error, DateTime StartedAt, DateTime? CompletedAt);

/// <summary>
/// Applies saved plans and destroys workspaces.
/// <list type="bullet">
/// <item>Plan-only runs may change real AWS only when <c>AllowRealAwsApply</c> is enabled; otherwise
/// the request is refused and a security alert is written to the audit log (Requirements 2.7, 3.5, 3.6).</item>
/// <item>An apply always applies the plan saved by that run (<c>tfplan-{runId}</c>), never a newer one.</item>
/// <item>The workspace lock and the run's apply status are claimed atomically, so two requests cannot both apply.</item>
/// <item>The Terraform process is killed on timeout, and the workspace is unlocked only after it has exited.</item>
/// <item>Credentials live in a per-operation directory that is deleted afterwards; output is scrubbed.</item>
/// </list>
/// </summary>
public class TerraformApplyService
{
    private static readonly ConcurrentDictionary<Guid, DestroyProgress> DestroyStatus = new();

    private readonly PlatformDbContext _db;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TerraformApplyService> _logger;
    private readonly FeatureFlagsConfig _flags;
    private readonly ExecutionConfig _execution;
    private readonly LocalStackConfig _localStack;
    private readonly IAuditLogger _auditLogger;

    public TerraformApplyService(
        PlatformDbContext db,
        IServiceScopeFactory scopeFactory,
        ILogger<TerraformApplyService> logger,
        IOptions<FeatureFlagsConfig> flags,
        IOptions<ExecutionConfig> execution,
        IOptions<LocalStackConfig> localStack,
        IAuditLogger auditLogger)
    {
        _db = db;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _flags = flags.Value;
        _execution = execution.Value;
        _localStack = localStack.Value;
        _auditLogger = auditLogger;
    }

    public static DestroyProgress? GetDestroyProgress(Guid workspaceId) =>
        DestroyStatus.TryGetValue(workspaceId, out var p) ? p : null;

    // ------------------------------------------------------------------------------------------
    // Apply
    // ------------------------------------------------------------------------------------------

    public async Task<OperationStartResult> StartApplyAsync(Guid runId, string userId, CancellationToken ct)
    {
        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null) return new(OperationStartStatus.NotFound, "Run not found");
        if (run.Status != RunStatus.Success)
            return new(OperationStartStatus.Invalid, "Can only apply a successful plan");
        if (run.ExecutionMode == ExecutionMode.LocalApply)
            return new(OperationStartStatus.Invalid,
                "Local-apply runs are applied to LocalStack automatically when the run executes. Start a new run to apply again.");
        if (!_flags.AllowRealAwsApply)
        {
            await AuditAsync(run, userId, "security_alert.apply_blocked", "denied",
                new() { ["reason"] = "Plan-only runs cannot be applied to real AWS while AllowRealAwsApply is disabled" }, ct);
            return new(OperationStartStatus.Blocked,
                "Applying to real AWS is disabled. This platform runs in plan-only mode; an administrator can enable " +
                "Platform:FeatureFlags:AllowRealAwsApply to allow applies.");
        }
        if (run.ApplyStatus == "success") return new(OperationStartStatus.Conflict, "Already applied");

        var sourceDir = run.SourceRef?.Repository;
        if (string.IsNullOrWhiteSpace(sourceDir))
            return new(OperationStartStatus.Invalid, "No source directory for this run");

        var workspace = await ExecutionVariableResolver.FindWorkspaceAsync(_db, run.WorkspaceId, sourceDir, ct);
        var workingDir = TerraformWorkingDirectory.PathFor(TerraformWorkingDirectory.Root(_execution), workspace?.Id ?? run.WorkspaceId, run.Id, localStack: false);
        var planFile = Path.Combine(workingDir, TerraformWorkingDirectory.PlanFileName(run.Id));
        if (!File.Exists(planFile))
            return new(OperationStartStatus.Invalid,
                "The saved plan for this run was not found (it may have expired or been applied). Start a new run.");

        // Atomic claims: run apply status first, then the workspace lock.
        var claimed = await _db.Runs
            .Where(r => r.Id == runId && (r.ApplyStatus == null || (r.ApplyStatus != "running" && r.ApplyStatus != "success")))
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ApplyStatus, "running")
                .SetProperty(r => r.ApplyStartedAt, DateTime.UtcNow)
                .SetProperty(r => r.ApplyError, (string?)null), ct);
        if (claimed == 0) return new(OperationStartStatus.Conflict, "Apply already in progress or completed");

        bool locked;
        try
        {
            locked = workspace is null || !_flags.EnableWorkspaceLocking || await TryLockAsync(workspace.Id, runId.ToString(), ct);
        }
        catch
        {
            // Release the claim so the run is not left looking like an apply is in progress.
            await _db.Runs.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.ApplyStatus, run.ApplyStatus), CancellationToken.None);
            throw;
        }
        if (!locked)
        {
            await _db.Runs.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.ApplyStatus, run.ApplyStatus), ct);
            return new(OperationStartStatus.Conflict, "Workspace is locked by another operation");
        }

        await AuditAsync(run, userId, "apply.started", "success", null, ct);
        _ = Task.Run(() => RunApplyInBackgroundAsync(runId, workspace?.Id, sourceDir, workingDir, userId));
        return OperationStartResult.Started("Apply started");
    }

    private async Task RunApplyInBackgroundAsync(Guid runId, Guid? workspaceId, string sourceDir, string workingDir, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var merger = scope.ServiceProvider.GetRequiredService<IVariableMerger>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<TerraformApplyService>>();
        var run = await db.Runs.FirstAsync(r => r.Id == runId);
        ExecutionEnvironment? env = null;
        try
        {
            var workspace = workspaceId is null ? null : await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId);
            var variables = await ExecutionVariableResolver.ResolveAsync(merger, workspace, CancellationToken.None);
            env = ExecutionEnvironmentBuilder.Build(variables, ExecutionMode.PlanOnly, _flags, _localStack, $"apply-{runId:N}");
            var logs = new List<ExecutionLogEntry>();
            var runner = new TerraformStageRunner(_execution.TerraformPath, workingDir, env, logs, run.CorrelationId, $"apply:{runId}", logger);

            var planFile = TerraformWorkingDirectory.PlanFileName(runId);
            var result = await runner.RunAsync("apply", new[] { "apply", "-input=false", "-no-color", planFile },
                _execution.ApplyTimeoutMs, CancellationToken.None);

            run.ApplyOutput = env.Scrubber.Scrub(result.Stdout + (result.Stderr.Length > 0 ? "\n--- STDERR ---\n" + result.Stderr : ""));
            run.ApplyStatus = result.Succeeded ? "success" : "failed";
            run.ApplyError = result.Succeeded ? null
                : result.TimedOut ? $"terraform apply exceeded the {_execution.ApplyTimeoutMs / 60000}-minute timeout and was stopped"
                : env.Scrubber.Scrub(string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr).Trim();

            // A saved plan is single-use; apply also writes state, which goes back to the user's folder.
            TryDelete(Path.Combine(workingDir, planFile));
            if (result.Succeeded)
            {
                try { TerraformWorkingDirectory.SyncStateBack(workingDir, workspace?.TerraformDirectoryPath ?? sourceDir); }
                catch (Exception ex) { logger.LogWarning(ex, "Could not copy state back after applying run {RunId}", runId); }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Apply failed for run {RunId}", runId);
            run.ApplyStatus = "failed";
            run.ApplyError = env?.Scrubber.Scrub(ex.Message) ?? ex.Message;
        }
        finally
        {
            env?.Dispose();
            run.ApplyCompletedAt = DateTime.UtcNow;
            run.UpdatedAt = DateTime.UtcNow;
            try { await db.SaveChangesAsync(); }
            catch (Exception ex) { logger.LogError(ex, "Could not save the apply result for run {RunId}", runId); }
            if (workspaceId is not null) await UnlockAsync(db, workspaceId.Value, runId.ToString());
            await AuditAsync(db, run, userId, "apply.completed", run.ApplyStatus ?? "unknown", null);
            await NotifyCompletedAsync(scope, runId, workspaceId ?? run.WorkspaceId, run.ApplyStatus ?? "failed");
        }
    }

    // ------------------------------------------------------------------------------------------
    // Destroy
    // ------------------------------------------------------------------------------------------

    public async Task<OperationStartResult> StartDestroyAsync(Guid workspaceId, string userId, CancellationToken ct)
    {
        var workspace = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null) return new(OperationStartStatus.NotFound, "Workspace not found");
        if (!_flags.AllowRealAwsApply)
        {
            await AuditAsync(null, userId, "security_alert.destroy_blocked", "denied",
                new() { ["workspaceId"] = workspaceId.ToString(), ["reason"] = "AllowRealAwsApply is disabled" }, ct);
            return new(OperationStartStatus.Blocked,
                "Destroying real AWS resources is disabled. An administrator can enable Platform:FeatureFlags:AllowRealAwsApply.");
        }
        if (!Directory.Exists(workspace.TerraformDirectoryPath))
            return new(OperationStartStatus.Invalid, "Terraform directory not found");
        if (_flags.EnableWorkspaceLocking && !await TryLockAsync(workspaceId, "destroy", ct))
            return new(OperationStartStatus.Conflict, "Workspace is locked by another operation");

        DestroyStatus[workspaceId] = new DestroyProgress("running", "", null, DateTime.UtcNow, null);
        await AuditAsync(null, userId, "destroy.started", "success", new() { ["workspaceId"] = workspaceId.ToString() }, ct);
        _ = Task.Run(() => RunDestroyInBackgroundAsync(workspace, userId));
        return OperationStartResult.Started("Destroy started");
    }

    private async Task RunDestroyInBackgroundAsync(WorkspaceEntity workspace, string userId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var merger = scope.ServiceProvider.GetRequiredService<IVariableMerger>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<TerraformApplyService>>();
        var started = DestroyStatus.TryGetValue(workspace.Id, out var p) ? p.StartedAt : DateTime.UtcNow;
        ExecutionEnvironment? env = null;
        var status = "failed";
        try
        {
            var root = TerraformWorkingDirectory.Root(_execution);
            var workingDir = TerraformWorkingDirectory.PathFor(root, workspace.Id, Guid.Empty, localStack: false);
            TerraformWorkingDirectory.Prepare(workspace.TerraformDirectoryPath, workingDir, false, null);

            var variables = await ExecutionVariableResolver.ResolveAsync(merger, workspace, CancellationToken.None);
            env = ExecutionEnvironmentBuilder.Build(variables, ExecutionMode.PlanOnly, _flags, _localStack, $"destroy-{workspace.Id:N}");
            env.Variables["TF_CLI_ARGS_init"] = "-backend=false";
            var logs = new List<ExecutionLogEntry>();
            var runner = new TerraformStageRunner(_execution.TerraformPath, workingDir, env, logs, Guid.NewGuid(), $"destroy:{workspace.Id}", logger);

            var init = await runner.RunAsync("init", new[] { "init", "-input=false", "-no-color" }, _execution.DefaultTimeoutMs, CancellationToken.None);
            ProcessRunResult? destroy = null;
            if (init.Succeeded)
                destroy = await runner.RunAsync("destroy", new[] { "destroy", "-auto-approve", "-input=false", "-no-color" },
                    _execution.ApplyTimeoutMs, CancellationToken.None);

            var output = string.Join("\n", logs.Select(l => l.Message));
            status = destroy?.Succeeded == true ? "success" : "failed";
            if (destroy?.Succeeded == true)
                TerraformWorkingDirectory.SyncStateBack(workingDir, workspace.TerraformDirectoryPath);
            DestroyStatus[workspace.Id] = new DestroyProgress(status, output,
                status == "success" ? null : "Terraform destroy failed", started, DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Destroy failed for workspace {WorkspaceId}", workspace.Id);
            DestroyStatus[workspace.Id] = new DestroyProgress("failed", "", env?.Scrubber.Scrub(ex.Message) ?? ex.Message, started, DateTime.UtcNow);
        }
        finally
        {
            env?.Dispose();
            await UnlockAsync(db, workspace.Id, "destroy");
            await AuditAsync(db, null, userId, "destroy.completed", status, new() { ["workspaceId"] = workspace.Id.ToString() });
        }
    }

    // ------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------

    // The lock owner is the run id (or "destroy"): workspaces.locked_by is varchar(40).
    private async Task<bool> TryLockAsync(Guid workspaceId, string owner, CancellationToken ct)
    {
        var updated = await _db.Workspaces
            .Where(w => w.Id == workspaceId && !w.IsLocked)
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.IsLocked, true)
                .SetProperty(w => w.LockedBy, owner)
                .SetProperty(w => w.LockedAt, DateTime.UtcNow), ct);
        return updated == 1;
    }

    private static async Task UnlockAsync(PlatformDbContext db, Guid workspaceId, string owner)
    {
        try
        {
            await db.Workspaces
                .Where(w => w.Id == workspaceId && w.LockedBy == owner)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(w => w.IsLocked, false)
                    .SetProperty(w => w.LockedBy, (string?)null)
                    .SetProperty(w => w.LockedAt, (DateTime?)null)
                    .SetProperty(w => w.UpdatedAt, DateTime.UtcNow));
        }
        catch { /* best effort; the recovery service releases stale locks */ }
    }

    private Task AuditAsync(Run? run, string userId, string operation, string outcome, Dictionary<string, object>? details, CancellationToken ct) =>
        AuditAsync(_auditLogger, run, userId, operation, outcome, details, ct);

    /// <summary>Audit from a background operation, in its own scope (the request scope is gone by then).</summary>
    private async Task AuditAsync(PlatformDbContext _, Run? run, string userId, string operation, string outcome,
        Dictionary<string, object>? details)
    {
        using var scope = _scopeFactory.CreateScope();
        await AuditAsync(scope.ServiceProvider.GetRequiredService<IAuditLogger>(), run, userId, operation, outcome, details);
    }

    private static async Task AuditAsync(IAuditLogger auditLogger, Run? run, string userId, string operation, string outcome,
        Dictionary<string, object>? details, CancellationToken ct = default)
    {
        try
        {
            await auditLogger.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                Timestamp = DateTime.UtcNow,
                UserId = userId,
                Operation = operation,
                TargetEnvironment = run?.Environment.ToString(),
                TargetRunId = run?.Id,
                Outcome = outcome,
                Details = details,
                CorrelationId = run?.CorrelationId,
            }, ct);
        }
        catch { /* auditing must not break the operation */ }
    }

    private static async Task NotifyCompletedAsync(IServiceScope scope, Guid runId, Guid? workspaceId, string status)
    {
        if (workspaceId is null) return;
        try
        {
            var wiring = scope.ServiceProvider.GetRequiredService<IIntegrationWiringService>();
            await wiring.OnRunCompletedAsync(runId.ToString(), workspaceId.Value.ToString(), status);
        }
        catch { /* best effort */ }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
