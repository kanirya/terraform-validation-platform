using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Analysis;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Execution;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// AI assistant and agent endpoints.
/// <list type="bullet">
/// <item>Every workspace-scoped call checks the caller's permission on that workspace: reading and
/// scanning need "plan"; agent runs that change files or state need "apply".</item>
/// <item>Configuration and state are read from the workspace's own directory, and secrets are
/// redacted before anything is sent to the AI provider.</item>
/// <item>Live AWS scans use the workspace's credentials and region.</item>
/// </list>
/// </summary>
[ApiController]
[Route("api/v1/ai")]
[Authorize(Policy = "OperatorOrAdmin")]
[EnableRateLimiting("ai")]
public class AiController : ControllerBase
{
    private readonly IAiService _aiService;
    private readonly IRunRepository _runRepository;
    private readonly IDriftDetector _driftDetector;
    private readonly IDriftReportRepository _driftReportRepository;
    private readonly IWorkspaceRepository _workspaceRepository;
    private readonly IWorkspaceService _workspaceService;
    private readonly IAwsResourceScanner _awsScanner;
    private readonly IOptionsMonitor<AiConfig> _aiConfig;
    private readonly WorkspaceAccessService _access;
    private readonly IWorkspacePathResolver _pathResolver;
    private readonly IVariableMerger _variableMerger;
    private readonly ILogger<AiController> _logger;

    public AiController(
        IAiService aiService,
        IRunRepository runRepository,
        IDriftDetector driftDetector,
        IDriftReportRepository driftReportRepository,
        IWorkspaceRepository workspaceRepository,
        IWorkspaceService workspaceService,
        IAwsResourceScanner awsScanner,
        IOptionsMonitor<AiConfig> aiConfig,
        WorkspaceAccessService access,
        IWorkspacePathResolver pathResolver,
        IVariableMerger variableMerger,
        ILogger<AiController> logger)
    {
        _aiService = aiService;
        _runRepository = runRepository;
        _driftDetector = driftDetector;
        _driftReportRepository = driftReportRepository;
        _workspaceRepository = workspaceRepository;
        _workspaceService = workspaceService;
        _awsScanner = awsScanner;
        _aiConfig = aiConfig;
        _access = access;
        _pathResolver = pathResolver;
        _variableMerger = variableMerger;
        _logger = logger;
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static IActionResult Invalid(string message) =>
        new BadRequestObjectResult(new { error = new { code = "INVALID_REQUEST", message } });

    private static IActionResult NotFoundError(string message) =>
        new NotFoundObjectResult(new { error = new { code = "NOT_FOUND", message } });

    /// <summary>Parses and loads a workspace the caller may use with <paramref name="permission"/>.</summary>
    private async Task<(WorkspaceEntity? Workspace, IActionResult? Error)> LoadWorkspaceAsync(string? workspaceId, string permission, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
            return (null, Invalid("'workspaceId' field is required"));
        if (!Guid.TryParse(workspaceId, out var id))
            return (null, Invalid("'workspaceId' is not a valid id"));

        var workspace = await _workspaceRepository.GetByIdAsync(id, ct);
        if (workspace is null || !await _access.CanAccessWorkspaceAsync(User, id, "read", ct))
            return (null, NotFoundError($"Workspace '{workspaceId}' not found"));
        if (!await _access.CanAccessWorkspaceAsync(User, id, permission, ct))
            return (null, new ObjectResult(new { error = new { code = "FORBIDDEN", message = $"You do not have '{permission}' permission on this workspace" } }) { StatusCode = 403 });
        return (workspace, null);
    }

    private string WorkspaceDirectory(WorkspaceEntity workspace) =>
        _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

    private static async Task<string> ReadConfigAsync(string dir, CancellationToken ct)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var tfFile in Directory.GetFiles(dir, "*.tf").Where(f => !Path.GetFileName(f).StartsWith("_platform_")))
        {
            sb.AppendLine($"// --- {Path.GetFileName(tfFile)} ---");
            sb.AppendLine(await System.IO.File.ReadAllTextAsync(tfFile, ct));
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static async Task<string?> ReadStateAsync(string dir, CancellationToken ct)
    {
        var statePath = Path.Combine(dir, "terraform.tfstate");
        return System.IO.File.Exists(statePath) ? await System.IO.File.ReadAllTextAsync(statePath, ct) : null;
    }

    private async Task<string?> LatestPlanJsonAsync(WorkspaceEntity workspace, CancellationToken ct)
    {
        var runs = await _workspaceService.ListRunsForWorkspaceAsync(workspace.Id, workspace.TerraformDirectoryPath, ct);
        var latest = runs?.Where(r => r.PlanJson != null).OrderByDescending(r => r.CreatedAt).FirstOrDefault();
        // Older runs stored unmasked plans; mask again before the plan goes anywhere.
        return PlanSensitiveValueMasker.Mask(latest?.PlanJson);
    }

    private async Task<AgentTask> BuildAgentTaskAsync(string taskType, WorkspaceEntity workspace, string? instruction, bool dryRun,
        Dictionary<string, string>? parameters, CancellationToken ct) =>
        new(taskType, workspace.Id, instruction, dryRun, parameters,
            WorkspaceDirectory(workspace),
            await ExecutionVariableResolver.ResolveAsync(_variableMerger, workspace, ct));

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/review-plan
    // -----------------------------------------------------------------------

    [HttpPost("review-plan")]
    public async Task<IActionResult> ReviewPlan([FromBody] ReviewPlanRequest request, CancellationToken ct)
    {
        string planJson;
        if (!string.IsNullOrWhiteSpace(request.PlanJson))
        {
            planJson = PlanSensitiveValueMasker.Mask(request.PlanJson) ?? request.PlanJson;
        }
        else if (!string.IsNullOrWhiteSpace(request.RunId))
        {
            if (!Guid.TryParse(request.RunId, out var runId)) return Invalid("'runId' is not a valid id");
            var run = await _runRepository.FindByIdAsync(runId, ct);
            if (run is null || !await _access.CanAccessRunAsync(User, run, "read", ct))
                return NotFoundError($"Run '{request.RunId}' not found");
            planJson = PlanSensitiveValueMasker.Mask(run.PlanJson) ?? run.Report?.MarkdownContent ?? "{}";
        }
        else
        {
            return Invalid("Either 'runId' or 'planJson' must be provided");
        }

        var result = await _aiService.ReviewPlanAsync(planJson, null, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/fix-error
    // -----------------------------------------------------------------------

    [HttpPost("fix-error")]
    public async Task<IActionResult> FixError([FromBody] FixErrorRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Error))
            return Invalid("'error' field is required");

        var planJson = request.PlanJson is null ? null : PlanSensitiveValueMasker.Mask(request.PlanJson) ?? request.PlanJson;
        var result = await _aiService.SuggestFixAsync(request.Error, request.Config, planJson, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/generate
    // -----------------------------------------------------------------------

    [HttpPost("generate")]
    public async Task<IActionResult> Generate([FromBody] GenerateRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt))
            return Invalid("'prompt' field is required");

        var result = await _aiService.GenerateInfrastructureAsync(request.Prompt, request.ExistingConfig, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/explain-drift
    // -----------------------------------------------------------------------

    [HttpPost("explain-drift")]
    public async Task<IActionResult> ExplainDrift([FromBody] ExplainDriftRequest request, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "read", ct);
        if (error is not null) return error;

        string driftReportJson;
        if (!string.IsNullOrWhiteSpace(request.ReportId))
        {
            if (!Guid.TryParse(request.ReportId, out var reportId)) return Invalid("'reportId' is not a valid id");
            var report = await _driftReportRepository.GetByIdAsync(reportId, ct);
            if (report is null || report.WorkspaceId != workspace!.Id)
                return NotFoundError($"Drift report '{request.ReportId}' not found");
            driftReportJson = report.DriftedResourcesJson ?? "{}";
        }
        else
        {
            var reports = await _driftDetector.GetReportsAsync(workspace!.Id, 1, 1, ct);
            if (reports is null || !reports.Any())
                return NotFoundError("No drift reports found for this workspace");
            driftReportJson = reports.First().DriftedResourcesJson ?? "{}";
        }

        var result = await _aiService.ExplainDriftAsync(driftReportJson, null, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/analyze-infrastructure
    // -----------------------------------------------------------------------

    [HttpPost("analyze-infrastructure")]
    public async Task<IActionResult> AnalyzeInfrastructure([FromBody] AnalyzeInfrastructureRequest request, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "plan", ct);
        if (error is not null) return error;

        var dir = WorkspaceDirectory(workspace!);
        if (!Directory.Exists(dir))
            return BadRequest(new { error = new { code = "DIR_NOT_FOUND", message = "Terraform directory not found" } });

        var terraformConfig = await ReadConfigAsync(dir, ct);
        var stateJson = await ReadStateAsync(dir, ct);
        var planJson = await LatestPlanJsonAsync(workspace!, ct);

        // Resources that actually exist in the workspace's AWS account (not just what the state says).
        var awsResources = new Dictionary<string, string>();
        try
        {
            var live = await _awsScanner.ScanLiveResourcesAsync(workspace!.Id, request.Target, ct);
            foreach (var r in live.Resources.Take(500))
                awsResources[$"{r.ResourceType}:{r.ResourceId}"] = r.InState ? "in state" : "NOT in this workspace's state";
            if (live.Status != "success")
                awsResources["scan-status"] = live.Summary;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Live AWS scan failed for workspace {WorkspaceId}", workspace!.Id);
            awsResources["scan-status"] = "Live AWS scan failed; analysis is based on configuration and state only.";
        }

        var result = await _aiService.AnalyzeInfrastructureAsync(terraformConfig, stateJson, planJson, awsResources, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/context-chat
    // Legacy single-model, workspace-context-aware chat. The multi-model chat
    // endpoint (POST /api/v1/ai/chat) is served by AiChatController.
    // -----------------------------------------------------------------------

    [HttpPost("context-chat")]
    public async Task<IActionResult> Chat([FromBody] AiChatRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
            return Invalid("'message' field is required");

        string? terraformConfig = null;
        string? stateJson = null;

        if (!string.IsNullOrWhiteSpace(request.WorkspaceId))
        {
            var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "read", ct);
            if (error is not null) return error;

            var dir = WorkspaceDirectory(workspace!);
            if (Directory.Exists(dir))
            {
                var contextType = request.Context?.ToLowerInvariant() ?? "all";
                if (contextType is "config" or "all")
                    terraformConfig = await ReadConfigAsync(dir, ct);
                if (contextType is "state" or "all")
                    stateJson = await ReadStateAsync(dir, ct);
                if (contextType is "plan" or "all")
                {
                    // Sent as its own section; appending it to the state JSON made the state unparsable.
                    var plan = await LatestPlanJsonAsync(workspace!, ct);
                    if (plan is not null)
                        terraformConfig = (terraformConfig ?? "") + "\n\n=== LATEST PLAN (JSON, sensitive values masked) ===\n" + plan;
                }
            }
        }

        var result = await _aiService.ChatAsync(request.Message, terraformConfig, stateJson, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/live-scan | state-drift | security-audit | cost-scan
    // Scans of the workspace's AWS account (or LocalStack with target "localstack").
    // -----------------------------------------------------------------------

    [HttpPost("agent/live-scan")]
    public async Task<IActionResult> AgentLiveScan([FromBody] AgentLiveScanRequest request, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "plan", ct);
        if (error is not null) return error;
        return Ok(await _awsScanner.ScanLiveResourcesAsync(workspace!.Id, request.Target, ct));
    }

    [HttpPost("agent/state-drift")]
    public async Task<IActionResult> AgentStateDrift([FromBody] AgentLiveScanRequest request, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "plan", ct);
        if (error is not null) return error;
        return Ok(await _awsScanner.CompareStateWithLiveAsync(workspace!.Id, request.Target, ct));
    }

    [HttpPost("agent/security-audit")]
    public async Task<IActionResult> AgentSecurityAudit([FromBody] AgentLiveScanRequest request, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "plan", ct);
        if (error is not null) return error;
        return Ok(await _awsScanner.RunSecurityAuditAsync(workspace!.Id, request.Target, ct));
    }

    [HttpPost("agent/cost-scan")]
    public async Task<IActionResult> AgentCostScan([FromBody] AgentLiveScanRequest request, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "plan", ct);
        if (error is not null) return error;
        return Ok(await _awsScanner.ScanCostOptimizationsAsync(workspace!.Id, request.Target, ct));
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/execute
    // -----------------------------------------------------------------------

    private static readonly string[] ValidTaskTypes =
        { "auto-fix", "auto-import", "auto-optimize", "auto-secure", "auto-remediate", "live-scan", "state-drift", "security-audit", "cost-scan", "custom" };

    [HttpPost("agent/execute")]
    public async Task<IActionResult> AgentExecute([FromBody] AgentExecuteRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.TaskType))
            return Invalid("'taskType' field is required");
        if (!ValidTaskTypes.Contains(request.TaskType))
            return Invalid($"Invalid taskType. Must be one of: {string.Join(", ", ValidTaskTypes)}");

        // Changing files or state needs the same permission as applying; a dry run only needs plan.
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, request.DryRun ? "plan" : "apply", ct);
        if (error is not null) return error;

        _logger.LogInformation("Agent execute request: TaskType={TaskType}, WorkspaceId={WorkspaceId}, DryRun={DryRun}",
            request.TaskType, workspace!.Id, request.DryRun);

        var task = await BuildAgentTaskAsync(request.TaskType, workspace, request.UserInstruction, request.DryRun, request.Parameters, ct);
        return Ok(await _aiService.ExecuteAgentTaskAsync(task, ct));
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/auto-fix
    // -----------------------------------------------------------------------

    [HttpPost("agent/auto-fix")]
    public async Task<IActionResult> AgentAutoFix([FromBody] AgentAutoFixRequest request, CancellationToken ct)
    {
        var dryRun = request.DryRun ?? false;
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, dryRun ? "plan" : "apply", ct);
        if (error is not null) return error;

        string? errorMessage = null;
        if (!string.IsNullOrWhiteSpace(request.RunId))
        {
            if (!Guid.TryParse(request.RunId, out var runId)) return Invalid("'runId' is not a valid id");
            var run = await _runRepository.FindByIdAsync(runId, ct);
            if (run is null || (run.WorkspaceId is not null && run.WorkspaceId != workspace!.Id))
                return NotFoundError($"Run '{request.RunId}' not found in this workspace");
            if (run.Error is not null)
                errorMessage = $"{run.Error.Code}: {run.Error.Message}";
        }
        else
        {
            var runs = await _workspaceService.ListRunsForWorkspaceAsync(workspace!.Id, workspace.TerraformDirectoryPath, ct);
            var failedRun = runs?
                .Where(r => r.Status == Domain.ValueObjects.RunStatus.Failed && r.Error is not null)
                .OrderByDescending(r => r.CreatedAt)
                .FirstOrDefault();
            if (failedRun?.Error is not null)
                errorMessage = $"{failedRun.Error.Code}: {failedRun.Error.Message}";
        }

        if (string.IsNullOrWhiteSpace(errorMessage))
            return BadRequest(new { error = new { code = "NO_ERROR", message = "No recent errors found for this workspace" } });

        var parameters = new Dictionary<string, string> { ["errorMessage"] = errorMessage };
        _logger.LogInformation("Agent auto-fix: WorkspaceId={WorkspaceId}", workspace!.Id);

        var task = await BuildAgentTaskAsync("auto-fix", workspace, null, dryRun, parameters, ct);
        return Ok(await _aiService.ExecuteAgentTaskAsync(task, ct));
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/auto-import
    // -----------------------------------------------------------------------

    [HttpPost("agent/auto-import")]
    public async Task<IActionResult> AgentAutoImport([FromBody] AgentAutoImportRequest request, CancellationToken ct)
    {
        var dryRun = request.DryRun ?? false;
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, dryRun ? "plan" : "apply", ct);
        if (error is not null) return error;

        _logger.LogInformation("Agent auto-import: WorkspaceId={WorkspaceId}", workspace!.Id);
        var task = await BuildAgentTaskAsync("auto-import", workspace, null, dryRun, null, ct);
        return Ok(await _aiService.ExecuteAgentTaskAsync(task, ct));
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/compliance-scan
    // -----------------------------------------------------------------------

    [HttpPost("agent/compliance-scan")]
    public async Task<IActionResult> AgentComplianceScan([FromBody] AgentComplianceScanRequest request, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(request.WorkspaceId, "plan", ct);
        if (error is not null) return error;

        _logger.LogInformation("Agent compliance-scan: WorkspaceId={WorkspaceId}", workspace!.Id);
        // Dry run: findings come back with proposed fixes, nothing is changed.
        var task = await BuildAgentTaskAsync("auto-secure", workspace,
            "Perform a full CIS benchmark compliance scan. Check all resources against AWS security best practices. For each finding, provide the exact file edit to fix it.",
            true, null, ct);
        return Ok(await _aiService.ExecuteAgentTaskAsync(task, ct));
    }

    // -----------------------------------------------------------------------
    // GET /api/v1/ai/agent/history/{workspaceId}
    // -----------------------------------------------------------------------

    [HttpGet("agent/history/{workspaceId}")]
    public async Task<IActionResult> GetAgentHistory(string workspaceId, CancellationToken ct)
    {
        var (workspace, error) = await LoadWorkspaceAsync(workspaceId, "read", ct);
        if (error is not null) return error;
        return Ok(Infrastructure.Services.AiService.GetAgentHistory(workspace!.Id));
    }

    // -----------------------------------------------------------------------
    // GET /api/v1/ai/config
    // -----------------------------------------------------------------------

    [HttpGet("config")]
    public IActionResult GetConfig()
    {
        var config = _aiConfig.CurrentValue;
        return Ok(new
        {
            provider = config.Provider,
            openAiModel = config.OpenAiModel,
            anthropicModel = config.AnthropicModel,
            enabled = config.Enabled,
            maxTokens = config.MaxTokens,
            openAiKeyConfigured = !string.IsNullOrWhiteSpace(config.OpenAiApiKey),
            anthropicKeyConfigured = !string.IsNullOrWhiteSpace(config.AnthropicApiKey)
        });
    }

    // -----------------------------------------------------------------------
    // PUT /api/v1/ai/config  (administrators only: it changes the provider and API keys for everyone)
    // -----------------------------------------------------------------------

    [HttpPut("config")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult UpdateConfig([FromBody] UpdateAiConfigRequest request)
    {
        // In-memory update (effective until restart).
        var config = _aiConfig.CurrentValue;

        if (request.Provider is not null)
        {
            var provider = request.Provider.Trim().ToLowerInvariant();
            if (provider is not ("openai" or "anthropic"))
                return Invalid("'provider' must be 'openai' or 'anthropic'");
            config.Provider = provider;
        }
        if (request.OpenAiApiKey is not null)
            config.OpenAiApiKey = request.OpenAiApiKey;
        if (request.OpenAiModel is not null)
            config.OpenAiModel = request.OpenAiModel;
        if (request.AnthropicApiKey is not null)
            config.AnthropicApiKey = request.AnthropicApiKey;
        if (request.AnthropicModel is not null)
            config.AnthropicModel = request.AnthropicModel;
        if (request.Enabled.HasValue)
            config.Enabled = request.Enabled.Value;
        if (request.MaxTokens.HasValue)
        {
            if (request.MaxTokens.Value is < 256 or > 32_000)
                return Invalid("'maxTokens' must be between 256 and 32000");
            config.MaxTokens = request.MaxTokens.Value;
        }

        _logger.LogInformation("AI configuration updated: provider={Provider}, enabled={Enabled}", config.Provider, config.Enabled);

        return Ok(new
        {
            provider = config.Provider,
            openAiModel = config.OpenAiModel,
            anthropicModel = config.AnthropicModel,
            enabled = config.Enabled,
            maxTokens = config.MaxTokens,
            openAiKeyConfigured = !string.IsNullOrWhiteSpace(config.OpenAiApiKey),
            anthropicKeyConfigured = !string.IsNullOrWhiteSpace(config.AnthropicApiKey)
        });
    }
}

// -----------------------------------------------------------------------
// Request DTOs
// -----------------------------------------------------------------------

public record ReviewPlanRequest(string? RunId, string? PlanJson);
public record FixErrorRequest(string Error, string? Config, string? PlanJson);
public record GenerateRequest(string Prompt, string? ExistingConfig);
public record ExplainDriftRequest(string WorkspaceId, string? ReportId);
/// <param name="Target">"aws", "localstack", or null to choose automatically.</param>
public record AnalyzeInfrastructureRequest(string WorkspaceId, string? Target = null);
public record AiChatRequest(string Message, string? WorkspaceId, string? Context);
public record UpdateAiConfigRequest(
    string? Provider,
    string? OpenAiApiKey,
    string? OpenAiModel,
    string? AnthropicApiKey,
    string? AnthropicModel,
    bool? Enabled,
    int? MaxTokens);

// --- Agent Request DTOs ---
public record AgentExecuteRequest(
    string TaskType,
    string WorkspaceId,
    string? UserInstruction,
    bool DryRun,
    Dictionary<string, string>? Parameters);

public record AgentAutoFixRequest(string WorkspaceId, string? RunId, bool? DryRun = null);
public record AgentAutoImportRequest(string WorkspaceId, bool? DryRun = null);
public record AgentComplianceScanRequest(string WorkspaceId);
/// <param name="Target">"aws" (the workspace's account, default when it has credentials), "localstack", or null.</param>
public record AgentLiveScanRequest(string WorkspaceId, string? Target = null);
