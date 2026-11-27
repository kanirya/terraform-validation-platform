namespace TerraformValidation.Application.Interfaces;

public interface IAiService
{
    Task<AiReviewResult> ReviewPlanAsync(string planJson, string? terraformConfig, CancellationToken ct = default);
    Task<AiFixResult> SuggestFixAsync(string errorMessage, string? terraformConfig, string? planJson, CancellationToken ct = default);
    Task<AiGenerateResult> GenerateInfrastructureAsync(string prompt, string? existingConfig, CancellationToken ct = default);
    Task<AiDriftResult> ExplainDriftAsync(string driftReportJson, string? terraformConfig, CancellationToken ct = default);
    Task<AiInfraAnalysisResult> AnalyzeInfrastructureAsync(
        string terraformConfig,
        string? stateJson,
        string? planJson,
        Dictionary<string, string> awsResources,
        CancellationToken ct = default);
    Task<AiChatResponse> ChatAsync(string message, string? terraformConfig, string? stateJson, CancellationToken ct = default);

    // --- Agentic AI: Autonomous Actions ---

    Task<AgentExecutionResult> ExecuteAgentTaskAsync(AgentTask task, CancellationToken ct = default);
}

public record AgentTask(
    string TaskType, // "auto-fix", "auto-import", "auto-optimize", "auto-secure", "auto-remediate", "custom"
    Guid WorkspaceId,
    string? UserInstruction, // Natural language instruction for custom tasks
    bool DryRun, // If true, only show what would be done
    Dictionary<string, string>? Parameters,
    string? SourceDirectory = null,          // the workspace's Terraform directory (edits are applied here)
    TerraformValidation.Application.DTOs.ExecutionVariables? Variables = null); // credentials/variables for terraform commands

public record AgentExecutionResult(
    string Status, // "success", "partial", "failed", "dry-run"
    List<AgentAction> ActionsPerformed,
    List<AgentAction> ActionsPending,
    string Summary,
    string? Error);

public record AgentAction(
    string Type, // "command", "file-edit", "api-call", "import", "notification"
    string Description,
    string? Command, // terraform command or CLI command
    string? FilePath, // file that was/would be modified
    string? Before, // content before change
    string? After, // content after change
    string Status, // "completed", "pending", "failed", "skipped"
    string? Output); // command output or result

public record AiReviewResult(
    string Summary,
    string RiskLevel, // "low", "medium", "high", "critical"
    List<AiReviewFinding> Findings,
    string? CostImpact,
    string? SecurityNotes);

public record AiReviewFinding(
    string Category, // "risk", "security", "cost", "best-practice"
    string Severity, // "info", "warning", "error"
    string Resource,
    string Message,
    string? Suggestion);

public record AiFixResult(
    string Explanation,
    List<AiFixSuggestion> Suggestions,
    string? AutoFixAvailable);

public record AiFixSuggestion(
    string Title,
    string Description,
    string? CodeSnippet,
    string? Command);

public record AiGenerateResult(
    string Description,
    string TerraformCode,
    List<string> ResourcesCreated,
    string? Notes);

public record AiDriftResult(
    string Explanation,
    string LikelyCause,
    string RecommendedAction, // "accept", "revert", "update-config"
    List<AiDriftDetail> Details);

public record AiDriftDetail(
    string Resource,
    string Change,
    string PossibleReason);

// --- Infrastructure Analysis types ---

public record AiInfraAnalysisResult(
    string OverallHealth, // "healthy", "attention-needed", "critical"
    List<AiCodeSuggestion> CodeSuggestions,
    List<AiSecurityFinding> SecurityFindings,
    List<AiCostOptimization> CostOptimizations,
    List<AiDriftItem> StateDiscrepancies,
    string? ArchitectureNotes);

public record AiCodeSuggestion(
    string File,
    string Description,
    string CurrentCode,
    string SuggestedCode,
    string Reason);

public record AiSecurityFinding(
    string Severity, // "critical", "high", "medium", "low"
    string Resource,
    string Issue,
    string Remediation,
    string? CodeFix);

public record AiCostOptimization(
    string Resource,
    string CurrentCost,
    string OptimizedCost,
    string Suggestion,
    string? CodeChange);

public record AiDriftItem(
    string Resource,
    string ExpectedState,
    string ActualState,
    string Action, // "import", "update-config", "destroy-orphan"
    string? Command);

// --- Chat types ---

public record AiChatResponse(
    string Response,
    List<AiCodeSuggestion>? Suggestions,
    List<string>? Actions);
