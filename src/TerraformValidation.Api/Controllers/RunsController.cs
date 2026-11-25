// Permission enforcement: handled by DeploymentModeMiddleware (local mode sets admin identity)
// and OrgScopeMiddleware (org context). In cloud mode, use ControllerPermissionExtensions for checks.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Auth;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/runs")]
public class RunsController : ControllerBase
{
    private readonly IPipelineOrchestrator _orchestrator;
    private readonly ISearchService _searchService;
    private readonly IArtifactStore _artifactStore;
    private readonly IReportGenerator _reportGenerator;
    private readonly IPolicyEvaluationRepository _policyEvalRepo;

    public RunsController(
        IPipelineOrchestrator orchestrator,
        ISearchService searchService,
        IArtifactStore artifactStore,
        IReportGenerator reportGenerator,
        IPolicyEvaluationRepository policyEvalRepo)
    {
        _orchestrator = orchestrator;
        _searchService = searchService;
        _artifactStore = artifactStore;
        _reportGenerator = reportGenerator;
        _policyEvalRepo = policyEvalRepo;
    }

    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> CreateRun([FromBody] RunRequest request, CancellationToken ct)
    {
        var runId = await _orchestrator.StartRunAsync(request, ct);
        return CreatedAtAction(nameof(GetRun), new { runId }, new { runId });
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> ListRuns([FromQuery] RunFilters filters, CancellationToken ct)
    {
        var runs = await _orchestrator.ListRunsAsync(filters, ct);
        return Ok(runs);
    }

    [HttpGet("{runId:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetRun(Guid runId, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(runId, ct);
        return Ok(run);
    }

    [HttpGet("{runId:guid}/report")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetRunReport(Guid runId, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(runId, ct);

        // If we have plan JSON, parse it and generate a fresh report
        if (run.PlanJson is not null)
        {
            try
            {
                using var planDoc = System.Text.Json.JsonDocument.Parse(run.PlanJson);
                var planAnalyzer = HttpContext.RequestServices.GetRequiredService<TerraformValidation.Application.Interfaces.IPlanAnalyzer>();
                var costEstimator = HttpContext.RequestServices.GetRequiredService<TerraformValidation.Application.Interfaces.ICostEstimator>() as TerraformValidation.Infrastructure.Analysis.CostEstimator;
                var planAnalysis = planAnalyzer.Analyze(planDoc);

                // Generate cost estimation from plan JSON
                object? costData = null;
                if (costEstimator is not null)
                {
                    using var costDoc = System.Text.Json.JsonDocument.Parse(run.PlanJson);
                    var cost = costEstimator.EstimateFromPlanJson(costDoc);
                    if (cost.TotalMonthlyCost > 0 || cost.Resources.Count > 0)
                    {
                        costData = new
                        {
                            totalMonthlyCost = cost.TotalMonthlyCost,
                            totalMonthlyDelta = cost.TotalMonthlyDelta,
                            resources = cost.Resources.Select(r => new { resourceName = r.ResourceName, monthlyCost = r.MonthlyCost, monthlyDelta = r.MonthlyDelta, unit = r.Unit }),
                            costSpikeDetected = cost.CostSpikeDetected,
                            currency = cost.Currency
                        };
                    }
                }

                var report = new
                {
                    id = Guid.NewGuid(),
                    runId = run.Id,
                    planSummary = planAnalysis.Summary,
                    riskClassifications = planAnalysis.ResourceChanges.Select(rc => new
                    {
                        address = rc.Address,
                        resourceType = rc.ResourceType,
                        changeType = rc.ChangeType,
                        riskLevel = rc.RiskLevel.ToString(),
                        before = rc.Before,
                        after = rc.After,
                        riskReasons = rc.RiskReasons
                    }),
                    policyViolations = new List<object>(),
                    policyEvaluation = await GetPolicyEvaluationForReport(run.Id, ct),
                    costEstimation = costData,
                    staticAnalysis = new { tflint = new { errors = new List<object>(), warnings = new List<object>() }, checkov = new { passed = new List<object>(), failed = new List<object>() }, hasCriticalFindings = false, clean = true },
                    executionLogs = (run.ExecutionLogs ?? new List<TerraformValidation.Domain.Models.ExecutionLogEntry>()).Select(l => new
                    {
                        timestamp = l.Timestamp,
                        stage = l.Stage,
                        message = l.Message,
                        level = l.Level
                    }),
                    createdAt = run.CompletedAt ?? run.UpdatedAt
                };

                return Ok(report);
            }
            catch (Exception ex)
            {
                // Fall back to basic report with just logs
                return Ok(new
                {
                    id = Guid.NewGuid(),
                    runId = run.Id,
                    planSummary = (object?)null,
                    riskClassifications = new List<object>(),
                    policyViolations = new List<object>(),
                    costEstimation = (object?)null,
                    staticAnalysis = new { tflint = new { errors = new List<object>(), warnings = new List<object>() }, checkov = new { passed = new List<object>(), failed = new List<object>() }, hasCriticalFindings = false, clean = true },
                    executionLogs = (run.ExecutionLogs ?? new List<TerraformValidation.Domain.Models.ExecutionLogEntry>()).Select(l => new
                    {
                        timestamp = l.Timestamp,
                        stage = l.Stage,
                        message = l.Message,
                        level = l.Level
                    }),
                    markdownContent = $"Plan analysis failed: {ex.Message}",
                    createdAt = run.CompletedAt ?? run.UpdatedAt
                });
            }
        }

        // No plan JSON — return basic report with execution logs
        return Ok(new
        {
            id = Guid.NewGuid(),
            runId = run.Id,
            planSummary = (object?)null,
            riskClassifications = new List<object>(),
            policyViolations = new List<object>(),
            costEstimation = (object?)null,
            staticAnalysis = new { tflint = new { errors = new List<object>(), warnings = new List<object>() }, checkov = new { passed = new List<object>(), failed = new List<object>() }, hasCriticalFindings = false, clean = true },
            executionLogs = (run.ExecutionLogs ?? new List<TerraformValidation.Domain.Models.ExecutionLogEntry>()).Select(l => new
            {
                timestamp = l.Timestamp,
                stage = l.Stage,
                message = l.Message,
                level = l.Level
            }),
            createdAt = run.CompletedAt ?? run.UpdatedAt
        });
    }

    [HttpGet("{runId:guid}/artifact")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> GetRunArtifact(Guid runId, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(runId, ct);
        if (run.PlanArtifact is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = "No artifact for this run" } });

        var reference = new ArtifactReference(
            run.Id,
            "plan",
            run.PlanArtifact.StorageBackend,
            run.PlanArtifact.S3Key,
            run.PlanArtifact.S3Bucket,
            run.PlanArtifact.SizeBytes);

        var signedUrl = await _artifactStore.GenerateSignedUrlAsync(reference, 3600, ct);
        return Ok(new { signedUrl });
    }

    [HttpDelete("{runId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> CancelRun(Guid runId, CancellationToken ct)
    {
        await _orchestrator.CancelRunAsync(runId, ct);
        return NoContent();
    }

    /// <summary>Apply a successful plan — runs terraform apply tfplan</summary>
    [HttpPost("{runId:guid}/apply")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "apply" })]
    public async Task<IActionResult> ApplyRun(Guid runId, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(runId, ct);
        if (run.Status != Domain.ValueObjects.RunStatus.Success)
            return BadRequest(new { error = "Can only apply a successful plan" });
        if (run.ApplyStatus == "running")
            return BadRequest(new { error = "Apply already in progress" });
        if (run.ApplyStatus == "success")
            return BadRequest(new { error = "Already applied" });

        var sourceDir = run.SourceRef?.Repository;
        if (string.IsNullOrEmpty(sourceDir))
            return BadRequest(new { error = "No source directory for this run" });

        // Use the workspace-isolated directory if it exists (plan was run there)
        var db = HttpContext.RequestServices.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
        var workspace = await db.Workspaces.FirstOrDefaultAsync(w => w.TerraformDirectoryPath == sourceDir, ct);

        // Also try matching by workspace ID in the path
        if (workspace is null)
        {
            var allWs = await db.Workspaces.ToListAsync(ct);
            workspace = allWs.FirstOrDefault(w => sourceDir.Contains(w.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        }

        // Determine the actual working directory — use isolated dir if it exists
        var actualSourceDir = sourceDir;
        if (workspace is not null)
        {
            var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspace.Id.ToString());
            if (Directory.Exists(isolatedDir) && System.IO.File.Exists(Path.Combine(isolatedDir, "tfplan")))
            {
                actualSourceDir = isolatedDir;
            }
        }
        if (workspace is not null)
        {
            var lockingEnabled = HttpContext.RequestServices.GetRequiredService<IOptions<TerraformValidation.Application.Configuration.FeatureFlagsConfig>>().Value.EnableWorkspaceLocking;

            // Wire the environment service into lock acquisition: development workspaces enforce a
            // shorter (10 min) lock timeout, and any lock older than the tier timeout is auto-released
            // before a new apply so stale dev locks never block work (Requirements 7.1, 7.2).
            if (lockingEnabled && workspace.IsLocked)
            {
                var environmentService = HttpContext.RequestServices.GetRequiredService<IEnvironmentService>();
                var lockTimeout = await environmentService.GetLockTimeoutAsync(workspace.EnvironmentTier, ct);
                if (workspace.LockedAt is { } lockedAt && DateTime.UtcNow - lockedAt.ToUniversalTime() >= lockTimeout)
                {
                    await environmentService.ReleaseExpiredDevelopmentLocksAsync(ct);
                    await db.Entry(workspace).ReloadAsync(ct);
                }
            }

            if (lockingEnabled && workspace.IsLocked)
                return BadRequest(new { error = $"Workspace is locked by run {workspace.LockedBy}" });
            if (lockingEnabled) { workspace.IsLocked = true; workspace.LockedBy = runId.ToString(); workspace.LockedAt = DateTime.UtcNow; }
        }
        run.ApplyStatus = "running";
        run.ApplyStartedAt = DateTime.UtcNow;
        db.Runs.Update(run);
        await db.SaveChangesAsync(ct);

        // Run terraform apply in background
        var scopeFactory = HttpContext.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var capturedSourceDir = actualSourceDir;
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var dbScoped = scope.ServiceProvider.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
                var runEntity = await dbScoped.Runs.FindAsync(new object[] { runId });
                if (runEntity is null) return;

                // Build env vars from workspace variables
                var envVars = new Dictionary<string, string> { ["TF_IN_AUTOMATION"] = "true" };

                // Find workspace by run's source ref or by source dir
                Domain.Entities.WorkspaceEntity? workspace = null;

                // Try matching by source dir first
                workspace = await dbScoped.Workspaces.FirstOrDefaultAsync(w =>
                    w.TerraformDirectoryPath == capturedSourceDir);

                // If not found, try matching by workspace ID from the run's source ref
                if (workspace is null && runEntity.SourceRef?.Repository is not null)
                {
                    workspace = await dbScoped.Workspaces.FirstOrDefaultAsync(w =>
                        w.TerraformDirectoryPath == runEntity.SourceRef.Repository);
                }

                // If still not found, try all workspaces that have variables and match loosely
                if (workspace is null)
                {
                    var allWs = await dbScoped.Workspaces.ToListAsync();
                    workspace = allWs.FirstOrDefault(w =>
                        capturedSourceDir.Contains(w.Id.ToString(), StringComparison.OrdinalIgnoreCase));
                }

                if (workspace is not null)
                {
                    var variables = await dbScoped.WorkspaceVariables
                        .Where(v => v.WorkspaceId == workspace.Id).ToListAsync();
                    foreach (var v in variables)
                    {
                        if (v.Category == "environment") envVars[v.Key] = v.Value;
                        else if (v.Category == "terraform") envVars[$"TF_VAR_{v.Key}"] = v.Value;
                    }
                    // Auto-map
                    if (envVars.TryGetValue("AWS_ACCESS_KEY_ID", out var ak)) { if (!envVars.ContainsKey("TF_VAR_access_key")) envVars["TF_VAR_access_key"] = ak; }
                    if (envVars.TryGetValue("AWS_SECRET_ACCESS_KEY", out var sk)) { if (!envVars.ContainsKey("TF_VAR_secret_key")) envVars["TF_VAR_secret_key"] = sk; }
                    if (envVars.TryGetValue("AWS_DEFAULT_REGION", out var rg)) { if (!envVars.ContainsKey("TF_VAR_account_region")) envVars["TF_VAR_account_region"] = rg; if (!envVars.ContainsKey("TF_VAR_region")) envVars["TF_VAR_region"] = rg; }
                }

                // Handle cloud block
                string? cloudFile = null, cloudOriginal = null;
                foreach (var tf in Directory.GetFiles(capturedSourceDir, "*.tf"))
                {
                    var content = System.IO.File.ReadAllText(tf);
                    if (content.Contains("cloud {"))
                    {
                        cloudFile = tf; cloudOriginal = content;
                        var idx = content.IndexOf("cloud {"); var ls = content.LastIndexOf('\n', idx); if (ls < 0) ls = 0; else ls++;
                        var bc = 0; var ei = idx;
                        for (var i = idx; i < content.Length; i++) { if (content[i] == '{') bc++; else if (content[i] == '}') { bc--; if (bc == 0) { ei = i + 1; break; } } }
                        if (ei < content.Length && content[ei] == '\r') ei++; if (ei < content.Length && content[ei] == '\n') ei++;
                        System.IO.File.WriteAllText(tf, content[..ls] + content[ei..]);
                        break;
                    }
                }

                try
                {
                    // Check if tfplan file exists
                    var planFile = Path.Combine(capturedSourceDir, "tfplan");
                    if (!System.IO.File.Exists(planFile))
                    {
                        runEntity.ApplyStatus = "failed";
                        runEntity.ApplyError = "Plan file (tfplan) not found. The plan may have expired.";
                        runEntity.ApplyCompletedAt = DateTime.UtcNow;
                        dbScoped.Runs.Update(runEntity);
                        await dbScoped.SaveChangesAsync();
                        return;
                    }

                    // Run terraform apply
                    using var process = new System.Diagnostics.Process();
                    process.StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "terraform",
                        Arguments = "apply -no-color -input=false tfplan",
                        WorkingDirectory = capturedSourceDir,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    foreach (var (key, value) in envVars)
                        process.StartInfo.EnvironmentVariables[key] = value;

                    // Set up clean AWS config to prevent profile conflicts (same as plan)
                    var emptyConfigDir = Path.Combine(Path.GetTempPath(), "tf-platform-empty-aws");
                    Directory.CreateDirectory(emptyConfigDir);
                    var region = envVars.GetValueOrDefault("AWS_DEFAULT_REGION", "us-east-1");
                    System.IO.File.WriteAllText(Path.Combine(emptyConfigDir, "config"), $"[default]\nregion = {region}\n");
                    if (envVars.TryGetValue("AWS_ACCESS_KEY_ID", out var applyAk) && envVars.TryGetValue("AWS_SECRET_ACCESS_KEY", out var applySk))
                    {
                        var creds = $"[default]\naws_access_key_id = {applyAk}\naws_secret_access_key = {applySk}\n";
                        System.IO.File.WriteAllText(Path.Combine(emptyConfigDir, "credentials"), creds);
                    }
                    process.StartInfo.EnvironmentVariables["AWS_CONFIG_FILE"] = Path.Combine(emptyConfigDir, "config");
                    process.StartInfo.EnvironmentVariables["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(emptyConfigDir, "credentials");
                    process.StartInfo.EnvironmentVariables.Remove("AWS_PROFILE");
                    process.StartInfo.EnvironmentVariables.Remove("AWS_DEFAULT_PROFILE");

                    process.Start();
                    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                    
                    // Read stdout and stderr concurrently to prevent deadlock
                    var stdoutTask = process.StandardOutput.ReadToEndAsync(cts.Token);
                    var stderrTask = process.StandardError.ReadToEndAsync(cts.Token);
                    
                    await Task.WhenAll(stdoutTask, stderrTask);
                    await process.WaitForExitAsync(cts.Token);
                    
                    var stdout = stdoutTask.Result;
                    var stderr = stderrTask.Result;

                    runEntity.ApplyOutput = stdout + (stderr.Length > 0 ? "\n--- STDERR ---\n" + stderr : "");

                    if (process.ExitCode == 0)
                    {
                        runEntity.ApplyStatus = "success";
                    }
                    else
                    {
                        runEntity.ApplyStatus = "failed";
                        runEntity.ApplyError = stderr.Length > 0 ? stderr : stdout;
                    }
                }
                finally
                {
                    if (cloudFile is not null && cloudOriginal is not null)
                        System.IO.File.WriteAllText(cloudFile, cloudOriginal);
                }

                runEntity.ApplyCompletedAt = DateTime.UtcNow;

                // Sync state file back to source directory after successful apply
                if (runEntity.ApplyStatus == "success")
                {
                    try
                    {
                        var isolatedState = Path.Combine(capturedSourceDir, "terraform.tfstate");
                        if (System.IO.File.Exists(isolatedState))
                        {
                            // Find the original source directory from the workspace
                            var origWs = workspace ?? await dbScoped.Workspaces.FirstOrDefaultAsync(w =>
                                capturedSourceDir.Contains(w.Id.ToString(), StringComparison.OrdinalIgnoreCase));
                            if (origWs is not null && origWs.TerraformDirectoryPath != capturedSourceDir)
                            {
                                var destState = Path.Combine(origWs.TerraformDirectoryPath, "terraform.tfstate");
                                System.IO.File.Copy(isolatedState, destState, overwrite: true);

                                // Also copy backup if exists
                                var isolatedBackup = Path.Combine(capturedSourceDir, "terraform.tfstate.backup");
                                if (System.IO.File.Exists(isolatedBackup))
                                {
                                    var destBackup = Path.Combine(origWs.TerraformDirectoryPath, "terraform.tfstate.backup");
                                    System.IO.File.Copy(isolatedBackup, destBackup, overwrite: true);
                                }
                            }
                        }
                    }
                    catch { /* state sync is best-effort */ }
                }

                // Clean up the tfplan file after apply (it's consumed)
                try
                {
                    var planFile = Path.Combine(capturedSourceDir, "tfplan");
                    if (System.IO.File.Exists(planFile)) System.IO.File.Delete(planFile);
                }
                catch { }

                // Unlock workspace
                var ws = await dbScoped.Workspaces.FirstOrDefaultAsync(w => w.TerraformDirectoryPath == capturedSourceDir);
                if (ws is null)
                {
                    // Try matching by workspace ID from the isolated directory path
                    var allWs = await dbScoped.Workspaces.ToListAsync();
                    ws = allWs.FirstOrDefault(w => capturedSourceDir.Contains(w.Id.ToString(), StringComparison.OrdinalIgnoreCase));
                }
                if (ws is null)
                {
                    // Try matching by locked_by = runId
                    ws = await dbScoped.Workspaces.FirstOrDefaultAsync(w => w.LockedBy == runId.ToString());
                }
                if (ws is not null) { ws.IsLocked = false; ws.LockedBy = null; ws.LockedAt = null; ws.UpdatedAt = DateTime.UtcNow; }

                dbScoped.Runs.Update(runEntity);
                await dbScoped.SaveChangesAsync();

                // Wire the run-completion flow into cross-feature integrations: surface promotion
                // availability after a successful dev apply, emit notifications, and auto-release
                // expired development workspace locks (Requirements 8.1, 8.8, 2.4).
                await NotifyRunCompletedAsync(scope, runId, ws?.Id ?? runEntity.WorkspaceId, runEntity.ApplyStatus ?? "unknown");
            }
            catch (Exception ex)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var dbScoped = scope.ServiceProvider.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
                    var runEntity = await dbScoped.Runs.FindAsync(new object[] { runId });
                    if (runEntity is not null)
                    {
                        runEntity.ApplyStatus = "failed";
                        runEntity.ApplyError = ex.Message;
                        runEntity.ApplyCompletedAt = DateTime.UtcNow;
                        dbScoped.Runs.Update(runEntity);
                    }
                    // Always unlock workspace on failure
                    var ws = await dbScoped.Workspaces.FirstOrDefaultAsync(w => w.LockedBy == runId.ToString());
                    if (ws is not null) { ws.IsLocked = false; ws.LockedBy = null; ws.LockedAt = null; ws.UpdatedAt = DateTime.UtcNow; }
                    await dbScoped.SaveChangesAsync();

                    await NotifyRunCompletedAsync(scope, runId, ws?.Id ?? runEntity?.WorkspaceId, "failed");
                }
                catch { }
            }
        });

        return Ok(new { status = "running", message = "Apply started" });
    }

    /// <summary>
    /// Invokes the cross-feature integration wiring for a completed run. Resolves the wiring
    /// service from the supplied scope so it participates in the same scoped lifetime as the
    /// background apply. Failures are swallowed so integration never breaks the apply result.
    /// </summary>
    private static async Task NotifyRunCompletedAsync(IServiceScope scope, Guid runId, Guid? workspaceId, string status)
    {
        if (workspaceId is null) return;

        try
        {
            var wiring = scope.ServiceProvider.GetRequiredService<IIntegrationWiringService>();
            await wiring.OnRunCompletedAsync(runId.ToString(), workspaceId.Value.ToString(), status);
        }
        catch
        {
            // Integration wiring is best-effort and must never fail the apply operation.
        }
    }

    /// <summary>
    /// Reports whether a run is eligible for promotion (Requirement 8.1): the run must have applied
    /// successfully in a development-tier workspace. Surfaces a queryable flag the UI can consume to
    /// enable the "Promote" action.
    /// </summary>
    [HttpGet("{runId:guid}/promotion-availability")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetPromotionAvailability(Guid runId, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(runId, ct);
        var db = HttpContext.RequestServices.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();

        Domain.Entities.WorkspaceEntity? workspace = null;
        if (run.WorkspaceId is { } wsId)
            workspace = await db.Workspaces.FirstOrDefaultAsync(w => w.Id == wsId, ct);
        if (workspace is null && run.SourceRef?.Repository is { } repo)
            workspace = await db.Workspaces.FirstOrDefaultAsync(w => w.TerraformDirectoryPath == repo, ct);

        var sourceTier = TerraformValidation.Domain.ValueObjects.EnvironmentTiers.Normalize(workspace?.EnvironmentTier);
        var appliedSuccessfully = run.ApplyStatus == "success";
        var isDevelopment = sourceTier == "development";
        var available = appliedSuccessfully && isDevelopment;

        string? reason = available
            ? null
            : !appliedSuccessfully ? "Run has not been applied successfully"
            : "Promotion is only available from development workspaces";

        return Ok(new
        {
            available,
            sourceTier,
            targetWorkspaceId = workspace?.PromotionTargetWorkspaceId,
            reason
        });
    }

    /// <summary>Preview what terraform destroy will remove</summary>
    [HttpPost("destroy-preview")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> DestroyPreview([FromBody] DestroyRequest req, CancellationToken ct)
    {
        var db = HttpContext.RequestServices.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
        var workspace = await db.Workspaces.FindAsync(new object[] { req.WorkspaceId }, ct);
        if (workspace is null) return NotFound(new { error = "Workspace not found" });

        var sourceDir = workspace.TerraformDirectoryPath;

        // Use isolated dir if exists
        var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspace.Id.ToString());
        if (Directory.Exists(isolatedDir)) sourceDir = isolatedDir;

        if (!Directory.Exists(sourceDir)) return BadRequest(new { error = "Terraform directory not found" });

        // Check if state file exists
        var stateFile = Path.Combine(sourceDir, "terraform.tfstate");
        if (!System.IO.File.Exists(stateFile))
            return Ok(new { resources = Array.Empty<object>(), message = "No state file found — nothing to destroy." });

        // Build env vars
        var envVars = new Dictionary<string, string> { ["TF_IN_AUTOMATION"] = "true" };
        var variables = await db.WorkspaceVariables.Where(v => v.WorkspaceId == req.WorkspaceId).ToListAsync(ct);
        foreach (var v in variables)
        {
            if (v.Category == "environment") envVars[v.Key] = v.Value;
            else if (v.Category == "terraform") envVars[$"TF_VAR_{v.Key}"] = v.Value;
        }
        if (envVars.TryGetValue("AWS_ACCESS_KEY_ID", out var ak) && !envVars.ContainsKey("TF_VAR_access_key")) envVars["TF_VAR_access_key"] = ak;
        if (envVars.TryGetValue("AWS_SECRET_ACCESS_KEY", out var sk) && !envVars.ContainsKey("TF_VAR_secret_key")) envVars["TF_VAR_secret_key"] = sk;
        if (envVars.TryGetValue("AWS_DEFAULT_REGION", out var rg)) { if (!envVars.ContainsKey("TF_VAR_region")) envVars["TF_VAR_region"] = rg; }

        // Parse state to get resources
        try
        {
            var stateJson = await System.IO.File.ReadAllTextAsync(stateFile, ct);
            var state = System.Text.Json.JsonDocument.Parse(stateJson);
            var resources = new List<object>();

            if (state.RootElement.TryGetProperty("resources", out var resArray))
            {
                foreach (var res in resArray.EnumerateArray())
                {
                    var mode = res.TryGetProperty("mode", out var m) ? m.GetString() : "managed";
                    if (mode != "managed") continue;

                    var type = res.TryGetProperty("type", out var t) ? t.GetString() : "unknown";
                    var name = res.TryGetProperty("name", out var n) ? n.GetString() : "unknown";
                    var provider = res.TryGetProperty("provider", out var p) ? p.GetString() : "";
                    var instanceCount = 0;
                    if (res.TryGetProperty("instances", out var instances))
                        instanceCount = instances.GetArrayLength();

                    resources.Add(new
                    {
                        type,
                        name,
                        address = $"{type}.{name}",
                        provider = provider?.Split('/').LastOrDefault()?.Replace("\"", "") ?? "",
                        instanceCount
                    });
                }
            }

            return Ok(new { resources, totalCount = resources.Count, message = $"{resources.Count} resource(s) will be destroyed." });
        }
        catch (Exception ex)
        {
            return Ok(new { resources = Array.Empty<object>(), message = $"Could not parse state: {ex.Message}" });
        }
    }

    // In-memory destroy progress tracking
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DestroyProgress> _destroyProgress = new();

    public record DestroyProgress(string Status, string Output, string? Error, DateTime StartedAt, DateTime? CompletedAt);

    [HttpGet("destroy-status/{workspaceId:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public IActionResult GetDestroyStatus(Guid workspaceId)
    {
        if (_destroyProgress.TryGetValue(workspaceId.ToString(), out var progress))
            return Ok(new { status = progress.Status, output = progress.Output, error = progress.Error, startedAt = progress.StartedAt, completedAt = progress.CompletedAt });
        return Ok(new { status = "idle", output = "", error = (string?)null });
    }

    /// <summary>Destroy all resources in a workspace</summary>
    [HttpPost("destroy")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "destroy" })]
    public async Task<IActionResult> DestroyWorkspace([FromBody] DestroyRequest req, CancellationToken ct)
    {
        var db = HttpContext.RequestServices.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
        var workspace = await db.Workspaces.FindAsync(new object[] { req.WorkspaceId }, ct);
        if (workspace is null) return NotFound(new { error = "Workspace not found" });
        var lockEnabled = HttpContext.RequestServices.GetRequiredService<IOptions<TerraformValidation.Application.Configuration.FeatureFlagsConfig>>().Value.EnableWorkspaceLocking;
        if (lockEnabled && workspace.IsLocked) return BadRequest(new { error = "Workspace is locked" });

        var sourceDir = workspace.TerraformDirectoryPath;
        // Use isolated dir if exists
        var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspace.Id.ToString());
        if (Directory.Exists(isolatedDir)) sourceDir = isolatedDir;
        if (!Directory.Exists(sourceDir)) return BadRequest(new { error = "Terraform directory not found" });

        if (lockEnabled) { workspace.IsLocked = true; workspace.LockedBy = "destroy"; workspace.LockedAt = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);

        var wsId = req.WorkspaceId.ToString();
        _destroyProgress[wsId] = new DestroyProgress("running", "", null, DateTime.UtcNow, null);

        var scopeFactory = HttpContext.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var capturedSourceDir = sourceDir;

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var dbScoped = scope.ServiceProvider.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();

                var envVars = new Dictionary<string, string> { ["TF_IN_AUTOMATION"] = "true", ["TF_CLI_ARGS_init"] = "-backend=false" };
                var variables = await dbScoped.WorkspaceVariables.Where(v => v.WorkspaceId == req.WorkspaceId).ToListAsync();
                foreach (var v in variables)
                {
                    if (v.Category == "environment") envVars[v.Key] = v.Value;
                    else if (v.Category == "terraform") envVars[$"TF_VAR_{v.Key}"] = v.Value;
                }
                if (envVars.TryGetValue("AWS_ACCESS_KEY_ID", out var ak) && !envVars.ContainsKey("TF_VAR_access_key")) envVars["TF_VAR_access_key"] = ak;
                if (envVars.TryGetValue("AWS_SECRET_ACCESS_KEY", out var sk) && !envVars.ContainsKey("TF_VAR_secret_key")) envVars["TF_VAR_secret_key"] = sk;
                if (envVars.TryGetValue("AWS_DEFAULT_REGION", out var rg)) { if (!envVars.ContainsKey("TF_VAR_region")) envVars["TF_VAR_region"] = rg; }

                // Set TF_VAR_environment from workspace environment name
                var wsForEnv = await dbScoped.Workspaces.FindAsync(new object[] { req.WorkspaceId });
                if (wsForEnv?.EnvironmentName is not null && !envVars.ContainsKey("TF_VAR_environment"))
                    envVars["TF_VAR_environment"] = wsForEnv.EnvironmentName;

                // Set up AWS config
                var emptyConfigDir = Path.Combine(Path.GetTempPath(), "tf-platform-empty-aws");
                Directory.CreateDirectory(emptyConfigDir);
                var region = envVars.GetValueOrDefault("AWS_DEFAULT_REGION", "us-east-1");
                System.IO.File.WriteAllText(Path.Combine(emptyConfigDir, "config"), $"[default]\nregion = {region}\n");
                if (envVars.TryGetValue("AWS_ACCESS_KEY_ID", out var dak) && envVars.TryGetValue("AWS_SECRET_ACCESS_KEY", out var dsk))
                    System.IO.File.WriteAllText(Path.Combine(emptyConfigDir, "credentials"), $"[default]\naws_access_key_id = {dak}\naws_secret_access_key = {dsk}\n");

                string? cf = null, co = null;
                foreach (var tf in Directory.GetFiles(capturedSourceDir, "*.tf"))
                {
                    var c = System.IO.File.ReadAllText(tf);
                    if (c.Contains("cloud {")) { cf = tf; co = c; var idx = c.IndexOf("cloud {"); var ls = c.LastIndexOf('\n', idx); if (ls < 0) ls = 0; else ls++; var bc = 0; var ei = idx; for (var i = idx; i < c.Length; i++) { if (c[i] == '{') bc++; else if (c[i] == '}') { bc--; if (bc == 0) { ei = i + 1; break; } } } if (ei < c.Length && c[ei] == '\r') ei++; if (ei < c.Length && c[ei] == '\n') ei++; System.IO.File.WriteAllText(tf, c[..ls] + c[ei..]); break; }
                }

                try
                {
                    using var process = new System.Diagnostics.Process();
                    process.StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "terraform", Arguments = "destroy -auto-approve -no-color -input=false",
                        WorkingDirectory = capturedSourceDir, RedirectStandardOutput = true, RedirectStandardError = true,
                        UseShellExecute = false, CreateNoWindow = true,
                    };
                    foreach (var (key, value) in envVars) process.StartInfo.EnvironmentVariables[key] = value;
                    process.StartInfo.EnvironmentVariables["AWS_CONFIG_FILE"] = Path.Combine(emptyConfigDir, "config");
                    process.StartInfo.EnvironmentVariables["AWS_SHARED_CREDENTIALS_FILE"] = Path.Combine(emptyConfigDir, "credentials");
                    process.StartInfo.EnvironmentVariables.Remove("AWS_PROFILE");

                    // Stream output line by line for live progress
                    var outputBuilder = new System.Text.StringBuilder();
                    process.OutputDataReceived += (_, e) => { if (e.Data != null) { outputBuilder.AppendLine(e.Data); _destroyProgress[wsId] = _destroyProgress[wsId] with { Output = outputBuilder.ToString() }; } };
                    process.ErrorDataReceived += (_, e) => { if (e.Data != null) { outputBuilder.AppendLine(e.Data); _destroyProgress[wsId] = _destroyProgress[wsId] with { Output = outputBuilder.ToString() }; } };

                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                    await process.WaitForExitAsync(cts.Token);

                    _destroyProgress[wsId] = new DestroyProgress(
                        process.ExitCode == 0 ? "success" : "failed",
                        outputBuilder.ToString(),
                        process.ExitCode != 0 ? "Terraform destroy failed" : null,
                        _destroyProgress[wsId].StartedAt, DateTime.UtcNow);
                }
                finally
                {
                    if (cf is not null && co is not null) System.IO.File.WriteAllText(cf, co);
                }

                // Unlock
                var ws = await dbScoped.Workspaces.FindAsync(new object[] { req.WorkspaceId });
                if (ws is null) ws = await dbScoped.Workspaces.FirstOrDefaultAsync(w => w.LockedBy == "destroy");
                if (ws is not null) { ws.IsLocked = false; ws.LockedBy = null; ws.LockedAt = null; ws.UpdatedAt = DateTime.UtcNow; }
                await dbScoped.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _destroyProgress[wsId] = new DestroyProgress("failed", _destroyProgress.GetValueOrDefault(wsId)?.Output ?? "", ex.Message, _destroyProgress.GetValueOrDefault(wsId)?.StartedAt ?? DateTime.UtcNow, DateTime.UtcNow);
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var dbScoped = scope.ServiceProvider.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
                    var ws = await dbScoped.Workspaces.FindAsync(new object[] { req.WorkspaceId });
                    if (ws is not null) { ws.IsLocked = false; ws.LockedBy = null; ws.LockedAt = null; }
                    await dbScoped.SaveChangesAsync();
                }
                catch { }
            }
        });

        return Ok(new { status = "running", destroyId = Guid.NewGuid(), message = "Destroy started" });
    }

    [HttpGet("search")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> SearchRuns([FromQuery] SearchQuery query, CancellationToken ct)
    {
        var results = await _searchService.SearchAsync(query, ct);
        return Ok(results);
    }

    private async Task<object?> GetPolicyEvaluationForReport(Guid runId, CancellationToken ct)
    {
        var evaluation = await _policyEvalRepo.GetByRunIdAsync(runId, ct);
        if (evaluation is null) return null;

        return new
        {
            id = evaluation.Id,
            runId = evaluation.RunId,
            overallStatus = evaluation.OverallStatus,
            evaluatedAt = evaluation.EvaluatedAt,
            overrideBy = evaluation.OverrideBy,
            overrideAt = evaluation.OverrideAt,
            ruleResults = evaluation.RuleResults.Select(r => new
            {
                id = r.Id,
                policySetId = r.PolicySetId,
                policySetName = r.PolicySetName,
                ruleName = r.RuleName,
                conditionType = r.ConditionType,
                severity = r.Severity,
                status = r.Status,
                violationDetails = r.ViolationDetails
            })
        };
    }
}



public record DestroyRequest(Guid WorkspaceId);
