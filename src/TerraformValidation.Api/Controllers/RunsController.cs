using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Analysis;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Execution;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// Runs: create, list, inspect, report, apply, destroy.
/// Every run-specific action checks access to the run's workspace (tenant isolation in cloud mode);
/// apply and destroy go through <see cref="TerraformApplyService"/>, which enforces plan-only mode.
/// </summary>
[ApiController]
[Route("api/v1/runs")]
public class RunsController : ControllerBase
{
    private readonly IPipelineOrchestrator _orchestrator;
    private readonly ISearchService _searchService;
    private readonly IArtifactStore _artifactStore;
    private readonly IPolicyEvaluationRepository _policyEvalRepo;
    private readonly WorkspaceAccessService _access;
    private readonly IRunRepository _runRepository;
    private readonly IReportRepository _reportRepository;
    private readonly IOrgContextAccessor _orgContext;
    private readonly PlatformDbContext _db;

    public RunsController(
        IPipelineOrchestrator orchestrator,
        ISearchService searchService,
        IArtifactStore artifactStore,
        IPolicyEvaluationRepository policyEvalRepo,
        WorkspaceAccessService access,
        IRunRepository runRepository,
        IReportRepository reportRepository,
        IOrgContextAccessor orgContext,
        PlatformDbContext db)
    {
        _orchestrator = orchestrator;
        _searchService = searchService;
        _artifactStore = artifactStore;
        _policyEvalRepo = policyEvalRepo;
        _access = access;
        _runRepository = runRepository;
        _reportRepository = reportRepository;
        _orgContext = orgContext;
        _db = db;
    }

    private string CurrentUserId =>
        User.FindFirst(ClaimTypes.Email)?.Value
        ?? WorkspaceAccessService.GetUserId(User)?.ToString()
        ?? "anonymous";

    private static ObjectResult Error(int status, string code, string message) =>
        new(new { error = new { code, message } }) { StatusCode = status };

    private IActionResult RunNotFound(Guid runId) =>
        NotFound(new { error = new { code = "NOT_FOUND", message = $"Run '{runId}' not found" } });

    /// <summary>Loads a run the caller may access; returns null (and a 404 result) otherwise.</summary>
    private async Task<(Run? Run, IActionResult? Denied)> LoadRunAsync(Guid runId, string permission, CancellationToken ct)
    {
        var run = await _runRepository.FindByIdAsync(runId, ct);
        if (run is null) return (null, RunNotFound(runId));
        // A run in another tenant is reported as not found rather than forbidden, so ids cannot be probed.
        if (!await _access.CanAccessRunAsync(User, run, "read", ct)) return (null, RunNotFound(runId));
        if (permission != "read" && !await _access.CanAccessRunAsync(User, run, permission, ct))
            return (null, Error(403, "FORBIDDEN", $"You do not have '{permission}' permission on this run's workspace"));
        return (run, null);
    }

    /// <summary>Removes secrets from data stored before masking and scrubbing existed.</summary>
    private void SanitizeForResponse(Run run)
    {
        // Work on a detached copy so the response-only changes can never be saved.
        _db.Entry(run).State = EntityState.Detached;
        run.PlanJson = PlanSensitiveValueMasker.Mask(run.PlanJson);
        if (run.ApplyOutput is not null) run.ApplyOutput = SanitizeHelper.Sanitize(run.ApplyOutput);
        if (run.ApplyError is not null) run.ApplyError = SanitizeHelper.Sanitize(run.ApplyError);
        if (run.ExecutionLogs is not null)
            run.ExecutionLogs = run.ExecutionLogs.Select(l => l with { Message = SanitizeHelper.Sanitize(l.Message) }).ToList();
    }

    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> CreateRun([FromBody] RunRequest request, CancellationToken ct)
    {
        var sourceDir = request.SourceRef?.Repository;
        WorkspaceEntity? workspace = null;

        if (request.WorkspaceId is { } wsId)
        {
            workspace = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == wsId, ct);
            if (workspace is null || !await _access.CanAccessWorkspaceAsync(User, wsId, "read", ct))
                return Error(404, "NOT_FOUND", $"Workspace '{wsId}' not found");
            if (!await _access.CanAccessWorkspaceAsync(User, wsId, "plan", ct))
                return Error(403, "FORBIDDEN", "You do not have 'plan' permission on this workspace");
            if (!string.IsNullOrWhiteSpace(sourceDir) &&
                !string.Equals(Path.GetFullPath(sourceDir), Path.GetFullPath(workspace.TerraformDirectoryPath), StringComparison.OrdinalIgnoreCase))
                return Error(400, "INVALID_SOURCE", "The source directory must be the workspace's Terraform directory");
            sourceDir = workspace.TerraformDirectoryPath;
        }
        else if (!_access.IsLocalMode)
        {
            return Error(400, "WORKSPACE_REQUIRED", "workspaceId is required");
        }
        else
        {
            // Local mode without a workspace: only directories inside the configured roots, or a registered workspace.
            if (string.IsNullOrWhiteSpace(sourceDir))
                return Error(400, "INVALID_SOURCE", "sourceRef.repository (a Terraform directory) is required");
            var full = Path.GetFullPath(sourceDir);
            var roots = HttpContext.RequestServices.GetRequiredService<IOptions<WorkspaceConfig>>().Value.AllowedRoots;
            var inRoots = roots.Any(r => IsWithin(full, r));
            var isWorkspace = await _db.Workspaces.AnyAsync(w => w.TerraformDirectoryPath == sourceDir, ct);
            if (!inRoots && !isWorkspace)
                return Error(400, "INVALID_SOURCE", "The directory is outside Platform:Workspace:AllowedRoots");
        }

        var normalized = request with
        {
            InitiatedBy = CurrentUserId,
            SourceRef = new SourceReference(sourceDir!, request.SourceRef?.CommitSha ?? "local"),
        };
        var runId = await _orchestrator.StartRunAsync(normalized, ct);
        return CreatedAtAction(nameof(GetRun), new { runId }, new { runId });
    }

    private static bool IsWithin(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return false;
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return path.Equals(r, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> ListRuns([FromQuery] RunFilters filters, CancellationToken ct)
    {
        var readable = await _access.ReadableWorkspaceIdsAsync(User, _orgContext.CurrentOrg, ct);
        var runs = await _runRepository.ListAsync(filters, readable, ct);
        // Lists carry summaries only; plan JSON, logs and apply output are on the run detail.
        foreach (var run in runs)
        {
            run.PlanJson = null;
            run.ExecutionLogs = null;
            run.ApplyOutput = null;
        }
        return Ok(runs);
    }

    [HttpGet("{runId:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetRun(Guid runId, CancellationToken ct)
    {
        var (run, denied) = await LoadRunAsync(runId, "read", ct);
        if (denied is not null) return denied;
        SanitizeForResponse(run!);
        return Ok(run);
    }

    [HttpGet("{runId:guid}/report")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetRunReport(Guid runId, CancellationToken ct)
    {
        var (run, denied) = await LoadRunAsync(runId, "read", ct);
        if (denied is not null) return denied;
        SanitizeForResponse(run!);

        var stored = await _reportRepository.GetByRunIdAsync(runId, ct);
        var policyEvaluation = await GetPolicyEvaluationForReport(run!.Id, ct);
        var logs = (run.ExecutionLogs ?? stored?.ExecutionLogs ?? new List<ExecutionLogEntry>())
            .Select(l => new { timestamp = l.Timestamp, stage = l.Stage, message = l.Message, level = l.Level });

        // Resource changes (with masked before/after values for the diff view) come from the plan.
        object? planSummary = stored?.PlanSummary;
        var riskClassifications = new List<object>();
        var highRisk = stored?.RiskClassifications?.Count(r => r.RiskLevel == RiskLevel.High) ?? 0;
        object? costData = null;
        string? planError = null;
        if (run.PlanJson is not null)
        {
            try
            {
                using var planDoc = System.Text.Json.JsonDocument.Parse(run.PlanJson);
                var planAnalyzer = HttpContext.RequestServices.GetRequiredService<IPlanAnalyzer>();
                var planAnalysis = planAnalyzer.Analyze(planDoc);
                planSummary = planAnalysis.Summary;
                highRisk = planAnalysis.ResourceChanges.Count(rc => rc.RiskLevel == RiskLevel.High);
                riskClassifications.AddRange(planAnalysis.ResourceChanges.Select(rc => new
                {
                    address = rc.Address,
                    resourceType = rc.ResourceType,
                    changeType = rc.ChangeType,
                    riskLevel = rc.RiskLevel.ToString(),
                    before = rc.Before,
                    after = rc.After,
                    riskReasons = rc.RiskReasons
                }));

                if (HttpContext.RequestServices.GetRequiredService<ICostEstimator>() is CostEstimator costEstimator)
                {
                    var cost = costEstimator.EstimateFromPlanJson(planDoc);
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
            }
            catch (Exception ex)
            {
                planError = $"Plan analysis failed: {ex.Message}";
            }
        }

        // Static analysis and policy violations are the stored results of the run, not placeholders.
        var sa = stored?.StaticAnalysis;
        var staticAnalysis = new
        {
            tflint = new { errors = sa?.TflintErrors ?? new(), warnings = sa?.TflintWarnings ?? new() },
            checkov = new { passed = sa?.CheckovPassed ?? new(), failed = sa?.CheckovFailed ?? new() },
            hasCriticalFindings = sa?.HasCriticalFindings ?? false,
            clean = sa?.Clean ?? false,
            notices = sa?.Notices ?? (sa is null ? new List<string> { "No static analysis result is stored for this run." } : new List<string>()),
        };
        var policyViolations = (stored?.PolicyViolations ?? new List<PolicyViolationData>())
            .Select(v => new { ruleName = v.RuleName, resource = v.Resource, description = v.Description, severity = v.Severity })
            .ToList();

        // CI gate (Requirement 12.4): fails on an unsuccessful run, blocking policy results or high-risk changes.
        var failOnHighRisk = HttpContext.RequestServices.GetRequiredService<IOptions<ExecutionConfig>>().Value.FailCiGateOnHighRisk;
        var blockingViolations = (stored?.PolicyViolations ?? new()).Count(v => !v.Severity.Equals("advisory", StringComparison.OrdinalIgnoreCase));
        var gateReasons = new List<string>();
        if (run.Status != RunStatus.Success) gateReasons.Add($"Run status is {run.Status}");
        if (blockingViolations > 0) gateReasons.Add($"{blockingViolations} blocking policy violation(s)");
        if (failOnHighRisk && highRisk > 0) gateReasons.Add($"{highRisk} high-risk change(s)");

        return Ok(new
        {
            id = stored?.Id ?? Guid.NewGuid(),
            runId = run.Id,
            planSummary,
            riskClassifications,
            policyViolations,
            policyEvaluation,
            costEstimation = costData,
            staticAnalysis,
            ciGate = new { passed = gateReasons.Count == 0, reasons = gateReasons },
            executionLogs = logs,
            markdownContent = planError ?? stored?.MarkdownContent,
            createdAt = stored?.CreatedAt ?? run.CompletedAt ?? run.UpdatedAt
        });
    }

    [HttpGet("{runId:guid}/artifact")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> GetRunArtifact(Guid runId, CancellationToken ct)
    {
        var (run, denied) = await LoadRunAsync(runId, "read", ct);
        if (denied is not null) return denied;
        if (run!.PlanArtifact is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = "No artifact for this run" } });

        var reference = new ArtifactReference(
            run.Id, "plan", run.PlanArtifact.StorageBackend, run.PlanArtifact.S3Key, run.PlanArtifact.S3Bucket, run.PlanArtifact.SizeBytes);
        var signedUrl = await _artifactStore.GenerateSignedUrlAsync(reference, 3600, ct);
        return Ok(new { signedUrl });
    }

    [HttpDelete("{runId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> CancelRun(Guid runId, CancellationToken ct)
    {
        var (_, denied) = await LoadRunAsync(runId, "plan", ct);
        if (denied is not null) return denied;
        await _orchestrator.CancelRunAsync(runId, ct);
        return NoContent();
    }

    /// <summary>
    /// Applies the plan saved by this run. Plan-only runs are refused unless
    /// <c>Platform:FeatureFlags:AllowRealAwsApply</c> is enabled.
    /// </summary>
    [HttpPost("{runId:guid}/apply")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> ApplyRun(Guid runId, CancellationToken ct)
    {
        var (_, denied) = await LoadRunAsync(runId, "apply", ct);
        if (denied is not null) return denied;

        var service = HttpContext.RequestServices.GetRequiredService<TerraformApplyService>();
        var result = await service.StartApplyAsync(runId, CurrentUserId, ct);
        return ToActionResult(result);
    }

    private IActionResult ToActionResult(OperationStartResult result) => result.Status switch
    {
        OperationStartStatus.Started => Ok(new { status = "running", message = result.Message }),
        OperationStartStatus.Blocked => Error(403, "APPLY_DISABLED", result.Message),
        OperationStartStatus.NotFound => Error(404, "NOT_FOUND", result.Message),
        OperationStartStatus.Conflict => Error(409, "CONFLICT", result.Message),
        _ => Error(400, "INVALID_REQUEST", result.Message),
    };

    /// <summary>
    /// Reports whether a run is eligible for promotion (Requirement 8.1): the run must have applied
    /// successfully in a development-tier workspace.
    /// </summary>
    [HttpGet("{runId:guid}/promotion-availability")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetPromotionAvailability(Guid runId, CancellationToken ct)
    {
        var (run, denied) = await LoadRunAsync(runId, "read", ct);
        if (denied is not null) return denied;

        var workspaceId = await _access.ResolveRunWorkspaceIdAsync(run!, ct);
        var workspace = workspaceId is null ? null : await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct);

        var sourceTier = EnvironmentTiers.Normalize(workspace?.EnvironmentTier);
        var appliedSuccessfully = run!.ApplyStatus == "success";
        var isDevelopment = sourceTier == "development";
        var available = appliedSuccessfully && isDevelopment;

        string? reason = available
            ? null
            : !appliedSuccessfully ? "Run has not been applied successfully"
            : "Promotion is only available from development workspaces";

        return Ok(new { available, sourceTier, targetWorkspaceId = workspace?.PromotionTargetWorkspaceId, reason });
    }

    /// <summary>Preview what terraform destroy will remove (read from the workspace's state).</summary>
    [HttpPost("destroy-preview")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> DestroyPreview([FromBody] DestroyRequest req, CancellationToken ct)
    {
        var workspace = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == req.WorkspaceId, ct);
        if (workspace is null || !await _access.CanAccessWorkspaceAsync(User, req.WorkspaceId, "read", ct))
            return Error(404, "NOT_FOUND", "Workspace not found");
        if (!Directory.Exists(workspace.TerraformDirectoryPath))
            return Error(400, "DIR_NOT_FOUND", "Terraform directory not found");

        // State is synced back to the workspace folder after every apply, so that is the source of truth.
        var stateFile = Path.Combine(workspace.TerraformDirectoryPath, "terraform.tfstate");
        if (!System.IO.File.Exists(stateFile))
            return Ok(new { resources = Array.Empty<object>(), message = "No state file found — nothing to destroy." });

        try
        {
            using var state = System.Text.Json.JsonDocument.Parse(await System.IO.File.ReadAllTextAsync(stateFile, ct));
            var resources = new List<object>();
            if (state.RootElement.TryGetProperty("resources", out var resArray))
            {
                foreach (var res in resArray.EnumerateArray())
                {
                    var mode = res.TryGetProperty("mode", out var m) ? m.GetString() : "managed";
                    if (mode != "managed") continue;
                    var type = res.TryGetProperty("type", out var t) ? t.GetString() : "unknown";
                    var name = res.TryGetProperty("name", out var n) ? n.GetString() : "unknown";
                    var module = res.TryGetProperty("module", out var mod) ? mod.GetString() : null;
                    var provider = res.TryGetProperty("provider", out var p) ? p.GetString() : "";
                    var instanceCount = res.TryGetProperty("instances", out var instances) ? instances.GetArrayLength() : 0;
                    resources.Add(new
                    {
                        type,
                        name,
                        address = module is null ? $"{type}.{name}" : $"{module}.{type}.{name}",
                        provider = provider?.Split('/').LastOrDefault()?.Replace("\"", "").TrimEnd(']') ?? "",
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

    [HttpGet("destroy-status/{workspaceId:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetDestroyStatus(Guid workspaceId, CancellationToken ct)
    {
        if (!await _access.CanAccessWorkspaceAsync(User, workspaceId, "read", ct))
            return Error(404, "NOT_FOUND", "Workspace not found");
        var progress = TerraformApplyService.GetDestroyProgress(workspaceId);
        if (progress is not null)
            return Ok(new { status = progress.Status, output = progress.Output, error = progress.Error, startedAt = progress.StartedAt, completedAt = progress.CompletedAt });
        return Ok(new { status = "idle", output = "", error = (string?)null });
    }

    /// <summary>Destroy all resources in a workspace (requires AllowRealAwsApply).</summary>
    [HttpPost("destroy")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "destroy" })]
    public async Task<IActionResult> DestroyWorkspace([FromBody] DestroyRequest req, CancellationToken ct)
    {
        if (!await _access.CanAccessWorkspaceAsync(User, req.WorkspaceId, "destroy", ct))
            return Error(403, "FORBIDDEN", "You do not have 'destroy' permission on this workspace");
        var service = HttpContext.RequestServices.GetRequiredService<TerraformApplyService>();
        var result = await service.StartDestroyAsync(req.WorkspaceId, CurrentUserId, ct);
        return result.Status == OperationStartStatus.Started
            ? Ok(new { status = "running", destroyId = Guid.NewGuid(), message = result.Message })
            : ToActionResult(result);
    }

    [HttpGet("search")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> SearchRuns([FromQuery] SearchQuery query, CancellationToken ct)
    {
        var readable = await _access.ReadableWorkspaceIdsAsync(User, _orgContext.CurrentOrg, ct);
        var results = await _searchService.SearchAsync(query, ct, readable);
        foreach (var run in results.Items)
        {
            run.PlanJson = null;
            run.ExecutionLogs = null;
            run.ApplyOutput = null;
        }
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
