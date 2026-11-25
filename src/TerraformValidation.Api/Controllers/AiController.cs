using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Api.Controllers;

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
    private readonly IConfiguration _configuration;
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
        IConfiguration configuration,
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
        _configuration = configuration;
        _logger = logger;
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/review-plan
    // -----------------------------------------------------------------------

    [HttpPost("review-plan")]
    public async Task<IActionResult> ReviewPlan([FromBody] ReviewPlanRequest request, CancellationToken ct)
    {
        string planJson;
        string? terraformConfig = null;

        if (!string.IsNullOrWhiteSpace(request.PlanJson))
        {
            planJson = request.PlanJson;
        }
        else if (!string.IsNullOrWhiteSpace(request.RunId))
        {
            var run = await _runRepository.GetByIdAsync(Guid.Parse(request.RunId), ct);
            if (run is null)
                return NotFound(new { error = new { code = "NOT_FOUND", message = $"Run '{request.RunId}' not found" } });

            // Use PlanJson from the run, fall back to report markdown
            planJson = run.PlanJson ?? run.Report?.MarkdownContent ?? "{}";
        }
        else
        {
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "Either 'runId' or 'planJson' must be provided" } });
        }

        var result = await _aiService.ReviewPlanAsync(planJson, terraformConfig, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/fix-error
    // -----------------------------------------------------------------------

    [HttpPost("fix-error")]
    public async Task<IActionResult> FixError([FromBody] FixErrorRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Error))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'error' field is required" } });

        var result = await _aiService.SuggestFixAsync(request.Error, request.Config, request.PlanJson, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/generate
    // -----------------------------------------------------------------------

    [HttpPost("generate")]
    public async Task<IActionResult> Generate([FromBody] GenerateRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'prompt' field is required" } });

        var result = await _aiService.GenerateInfrastructureAsync(request.Prompt, request.ExistingConfig, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/explain-drift
    // -----------------------------------------------------------------------

    [HttpPost("explain-drift")]
    public async Task<IActionResult> ExplainDrift([FromBody] ExplainDriftRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        string driftReportJson;

        if (!string.IsNullOrWhiteSpace(request.ReportId))
        {
            var report = await _driftReportRepository.GetByIdAsync(Guid.Parse(request.ReportId), ct);
            if (report is null)
                return NotFound(new { error = new { code = "NOT_FOUND", message = $"Drift report '{request.ReportId}' not found" } });
            driftReportJson = report.DriftedResourcesJson ?? "{}";
        }
        else
        {
            // Get the latest drift report for the workspace
            var reports = await _driftDetector.GetReportsAsync(Guid.Parse(request.WorkspaceId), 1, 1, ct);
            if (reports is null || !reports.Any())
                return NotFound(new { error = new { code = "NOT_FOUND", message = "No drift reports found for this workspace" } });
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
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        // Determine working directory: prefer isolated dir, fall back to workspace dir
        var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspace.Id.ToString());
        var workingDir = Directory.Exists(isolatedDir) ? isolatedDir : workspace.TerraformDirectoryPath;

        if (!Directory.Exists(workingDir))
            return BadRequest(new { error = new { code = "DIR_NOT_FOUND", message = "Terraform directory not found" } });

        // Read all .tf files
        var tfFiles = Directory.GetFiles(workingDir, "*.tf");
        var configBuilder = new System.Text.StringBuilder();
        foreach (var tfFile in tfFiles)
        {
            configBuilder.AppendLine($"// --- {Path.GetFileName(tfFile)} ---");
            configBuilder.AppendLine(await System.IO.File.ReadAllTextAsync(tfFile, ct));
            configBuilder.AppendLine();
        }
        var terraformConfig = configBuilder.ToString();

        // Read state file
        string? stateJson = null;
        var statePath = Path.Combine(isolatedDir, "terraform.tfstate");
        if (!System.IO.File.Exists(statePath))
            statePath = Path.Combine(workspace.TerraformDirectoryPath, "terraform.tfstate");
        if (System.IO.File.Exists(statePath))
            stateJson = await System.IO.File.ReadAllTextAsync(statePath, ct);

        // Get latest run's plan JSON
        string? planJson = null;
        var runs = await _workspaceService.ListRunsForWorkspaceAsync(workspace.Id, workspace.TerraformDirectoryPath, ct);
        var latestRun = runs?
            .Where(r => r.PlanJson != null)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefault();
        if (latestRun is not null)
            planJson = latestRun.PlanJson;

        // Gather AWS resource info from state (resource type -> count/names)
        var awsResources = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(stateJson))
        {
            try
            {
                using var stateDoc = System.Text.Json.JsonDocument.Parse(stateJson);
                if (stateDoc.RootElement.TryGetProperty("resources", out var resources))
                {
                    foreach (var resource in resources.EnumerateArray())
                    {
                        var type = resource.GetProperty("type").GetString() ?? "unknown";
                        var name = resource.GetProperty("name").GetString() ?? "unknown";
                        var address = $"{type}.{name}";
                        var instances = resource.TryGetProperty("instances", out var inst) ? inst.GetArrayLength() : 0;
                        awsResources[address] = $"{instances} instance(s)";
                    }
                }
            }
            catch (System.Text.Json.JsonException ex)
            {
                _logger.LogWarning(ex, "Failed to parse state JSON for AWS resource extraction");
            }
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
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'message' field is required" } });

        string? terraformConfig = null;
        string? stateJson = null;

        // If workspaceId provided, load context
        if (!string.IsNullOrWhiteSpace(request.WorkspaceId))
        {
            var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
            if (workspace is null)
                return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

            var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", workspace.Id.ToString());
            var workingDir = Directory.Exists(isolatedDir) ? isolatedDir : workspace.TerraformDirectoryPath;

            if (Directory.Exists(workingDir))
            {
                var contextType = request.Context?.ToLowerInvariant() ?? "all";

                // Load config if requested
                if (contextType is "config" or "all")
                {
                    var tfFiles = Directory.GetFiles(workingDir, "*.tf");
                    var configBuilder = new System.Text.StringBuilder();
                    foreach (var tfFile in tfFiles)
                    {
                        configBuilder.AppendLine($"// --- {Path.GetFileName(tfFile)} ---");
                        configBuilder.AppendLine(await System.IO.File.ReadAllTextAsync(tfFile, ct));
                        configBuilder.AppendLine();
                    }
                    terraformConfig = configBuilder.ToString();
                }

                // Load state if requested
                if (contextType is "state" or "all")
                {
                    var statePath = Path.Combine(isolatedDir, "terraform.tfstate");
                    if (!System.IO.File.Exists(statePath))
                        statePath = Path.Combine(workspace.TerraformDirectoryPath, "terraform.tfstate");
                    if (System.IO.File.Exists(statePath))
                        stateJson = await System.IO.File.ReadAllTextAsync(statePath, ct);
                }

                // Load plan if requested
                if (contextType is "plan" or "all")
                {
                    var runs = await _workspaceService.ListRunsForWorkspaceAsync(workspace.Id, workspace.TerraformDirectoryPath, ct);
                    var latestRun = runs?
                        .Where(r => r.PlanJson != null)
                        .OrderByDescending(r => r.CreatedAt)
                        .FirstOrDefault();
                    if (latestRun?.PlanJson is not null)
                    {
                        // Include plan as part of the state context for the AI
                        stateJson = (stateJson ?? "") + "\n\n=== LATEST PLAN ===\n" + latestRun.PlanJson;
                    }
                }
            }
        }

        var result = await _aiService.ChatAsync(request.Message, terraformConfig, stateJson, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/live-scan — Scan actual AWS resources
    // -----------------------------------------------------------------------

    [HttpPost("agent/live-scan")]
    public async Task<IActionResult> AgentLiveScan([FromBody] AgentLiveScanRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        var result = await _awsScanner.ScanLiveResourcesAsync(workspace.Id, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/state-drift — Compare TF state vs actual AWS
    // -----------------------------------------------------------------------

    [HttpPost("agent/state-drift")]
    public async Task<IActionResult> AgentStateDrift([FromBody] AgentLiveScanRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        var result = await _awsScanner.CompareStateWithLiveAsync(workspace.Id, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/security-audit — Run security audit against live AWS
    // -----------------------------------------------------------------------

    [HttpPost("agent/security-audit")]
    public async Task<IActionResult> AgentSecurityAudit([FromBody] AgentLiveScanRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        var result = await _awsScanner.RunSecurityAuditAsync(workspace.Id, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/cost-scan — Scan for cost optimizations
    // -----------------------------------------------------------------------

    [HttpPost("agent/cost-scan")]
    public async Task<IActionResult> AgentCostScan([FromBody] AgentLiveScanRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        var result = await _awsScanner.ScanCostOptimizationsAsync(workspace.Id, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/execute
    // -----------------------------------------------------------------------

    [HttpPost("agent/execute")]
    public async Task<IActionResult> AgentExecute([FromBody] AgentExecuteRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        if (string.IsNullOrWhiteSpace(request.TaskType))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'taskType' field is required" } });

        var validTaskTypes = new[] { "auto-fix", "auto-import", "auto-optimize", "auto-secure", "auto-remediate", "live-scan", "state-drift", "security-audit", "cost-scan", "custom" };
        if (!validTaskTypes.Contains(request.TaskType))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = $"Invalid taskType. Must be one of: {string.Join(", ", validTaskTypes)}" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        var task = new AgentTask(
            request.TaskType,
            workspace.Id,
            request.UserInstruction,
            request.DryRun,
            request.Parameters);

        _logger.LogInformation("Agent execute request: TaskType={TaskType}, WorkspaceId={WorkspaceId}, DryRun={DryRun}",
            request.TaskType, request.WorkspaceId, request.DryRun);

        var result = await _aiService.ExecuteAgentTaskAsync(task, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/auto-fix
    // -----------------------------------------------------------------------

    [HttpPost("agent/auto-fix")]
    public async Task<IActionResult> AgentAutoFix([FromBody] AgentAutoFixRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        // Get the latest error from runs
        string? errorMessage = null;
        if (!string.IsNullOrWhiteSpace(request.RunId))
        {
            var run = await _runRepository.GetByIdAsync(Guid.Parse(request.RunId), ct);
            if (run?.Error is not null)
                errorMessage = $"{run.Error.Code}: {run.Error.Message}";
        }
        else
        {
            var runs = await _workspaceService.ListRunsForWorkspaceAsync(workspace.Id, workspace.TerraformDirectoryPath, ct);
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
        var task = new AgentTask("auto-fix", workspace.Id, null, false, parameters);

        _logger.LogInformation("Agent auto-fix: WorkspaceId={WorkspaceId}, Error={Error}",
            request.WorkspaceId, errorMessage[..Math.Min(200, errorMessage.Length)]);

        var result = await _aiService.ExecuteAgentTaskAsync(task, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/auto-import
    // -----------------------------------------------------------------------

    [HttpPost("agent/auto-import")]
    public async Task<IActionResult> AgentAutoImport([FromBody] AgentAutoImportRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        var task = new AgentTask("auto-import", workspace.Id, null, false, null);

        _logger.LogInformation("Agent auto-import: WorkspaceId={WorkspaceId}", request.WorkspaceId);

        var result = await _aiService.ExecuteAgentTaskAsync(task, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/agent/compliance-scan
    // -----------------------------------------------------------------------

    [HttpPost("agent/compliance-scan")]
    public async Task<IActionResult> AgentComplianceScan([FromBody] AgentComplianceScanRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspaceId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'workspaceId' field is required" } });

        var workspace = await _workspaceRepository.GetByIdAsync(Guid.Parse(request.WorkspaceId), ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{request.WorkspaceId}' not found" } });

        var task = new AgentTask("auto-secure", workspace.Id,
            "Perform a full CIS benchmark compliance scan. Check all resources against AWS security best practices. For each finding, provide the exact file edit to fix it.",
            true, // dry-run by default for compliance scan — show findings with fix options
            null);

        _logger.LogInformation("Agent compliance-scan: WorkspaceId={WorkspaceId}", request.WorkspaceId);

        var result = await _aiService.ExecuteAgentTaskAsync(task, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // GET /api/v1/ai/agent/history/{workspaceId}
    // -----------------------------------------------------------------------

    [HttpGet("agent/history/{workspaceId}")]
    public IActionResult GetAgentHistory(string workspaceId)
    {
        if (!Guid.TryParse(workspaceId, out var wsId))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "Invalid workspaceId format" } });

        var history = Infrastructure.Services.AiService.GetAgentHistory(wsId);
        return Ok(history);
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
    // PUT /api/v1/ai/config
    // -----------------------------------------------------------------------

    [HttpPut("config")]
    public IActionResult UpdateConfig([FromBody] UpdateAiConfigRequest request)
    {
        // Note: In a production system, this would persist to a database or config store.
        // For now, we update the in-memory options (effective until restart).
        var config = _aiConfig.CurrentValue;

        if (request.Provider is not null)
            config.Provider = request.Provider;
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
            config.MaxTokens = request.MaxTokens.Value;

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
public record AnalyzeInfrastructureRequest(string WorkspaceId);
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

public record AgentAutoFixRequest(string WorkspaceId, string? RunId);
public record AgentAutoImportRequest(string WorkspaceId);
public record AgentComplianceScanRequest(string WorkspaceId);
public record AgentLiveScanRequest(string WorkspaceId);
