using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class AiService : IAiService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AiConfig _config;
    private readonly ILogger<AiService> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public AiService(
        IHttpClientFactory httpClientFactory,
        IOptions<AiConfig> config,
        ILogger<AiService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _config = config.Value;
        _logger = logger;
    }

    // -----------------------------------------------------------------------
    // Public API
    // -----------------------------------------------------------------------

    public async Task<AiReviewResult> ReviewPlanAsync(string planJson, string? terraformConfig, CancellationToken ct = default)
    {
        if (!IsEnabled())
        {
            return new AiReviewResult(
                "AI review is disabled or not configured.",
                "low",
                new List<AiReviewFinding>(),
                null,
                null);
        }

        var systemPrompt = @"You are a senior DevOps engineer reviewing a Terraform plan. Analyze for risks, security issues, cost impact, and best practices. Return JSON with this exact structure:
{
  ""summary"": ""brief summary of the plan"",
  ""riskLevel"": ""low|medium|high|critical"",
  ""findings"": [
    {
      ""category"": ""risk|security|cost|best-practice"",
      ""severity"": ""info|warning|error"",
      ""resource"": ""resource address"",
      ""message"": ""description of finding"",
      ""suggestion"": ""optional fix suggestion""
    }
  ],
  ""costImpact"": ""optional cost impact description"",
  ""securityNotes"": ""optional security notes""
}
Return ONLY valid JSON, no markdown fences.";

        var userContent = BuildUserContent("Terraform Plan JSON:", planJson, "Terraform Configuration:", terraformConfig);

        _logger.LogInformation("AI ReviewPlan request — provider={Provider}, model={Model}",
            _config.Provider, GetModel());

        var responseJson = await SendChatRequestAsync(systemPrompt, userContent, ct);
        return ParseResponse(responseJson, () => new AiReviewResult(
            "Failed to parse AI response.",
            "low",
            new List<AiReviewFinding>(),
            null,
            null));
    }

    public async Task<AiFixResult> SuggestFixAsync(string errorMessage, string? terraformConfig, string? planJson, CancellationToken ct = default)
    {
        if (!IsEnabled())
        {
            return new AiFixResult(
                "AI fix suggestions are disabled or not configured.",
                new List<AiFixSuggestion>(),
                null);
        }

        var systemPrompt = @"You are a Terraform expert. Given an error message and optionally Terraform configuration and plan output, explain the root cause and suggest fixes. Return JSON with this exact structure:
{
  ""explanation"": ""root cause explanation"",
  ""suggestions"": [
    {
      ""title"": ""short title"",
      ""description"": ""detailed description of the fix"",
      ""codeSnippet"": ""optional HCL code snippet"",
      ""command"": ""optional CLI command to run""
    }
  ],
  ""autoFixAvailable"": ""optional description if an auto-fix is possible""
}
Return ONLY valid JSON, no markdown fences.";

        var sb = new StringBuilder();
        sb.AppendLine("Error Message:");
        sb.AppendLine(errorMessage);
        if (!string.IsNullOrWhiteSpace(terraformConfig))
        {
            sb.AppendLine();
            sb.AppendLine("Terraform Configuration:");
            sb.AppendLine(terraformConfig);
        }
        if (!string.IsNullOrWhiteSpace(planJson))
        {
            sb.AppendLine();
            sb.AppendLine("Plan Output:");
            sb.AppendLine(planJson);
        }

        _logger.LogInformation("AI SuggestFix request — provider={Provider}, model={Model}",
            _config.Provider, GetModel());

        var responseJson = await SendChatRequestAsync(systemPrompt, sb.ToString(), ct);
        return ParseResponse(responseJson, () => new AiFixResult(
            "Failed to parse AI response.",
            new List<AiFixSuggestion>(),
            null));
    }

    public async Task<AiGenerateResult> GenerateInfrastructureAsync(string prompt, string? existingConfig, CancellationToken ct = default)
    {
        if (!IsEnabled())
        {
            return new AiGenerateResult(
                "AI generation is disabled or not configured.",
                "",
                new List<string>(),
                null);
        }

        var systemPrompt = @"You are a Terraform expert. Generate production-ready HCL code for the requested infrastructure. Follow best practices including: proper resource naming, tagging, least-privilege IAM, and modular structure. Return JSON with this exact structure:
{
  ""description"": ""brief description of what was generated"",
  ""terraformCode"": ""the complete HCL code"",
  ""resourcesCreated"": [""list"", ""of"", ""resource"", ""addresses""],
  ""notes"": ""optional notes about the generated code""
}
Return ONLY valid JSON, no markdown fences. Escape newlines in terraformCode as \\n.";

        var userContent = string.IsNullOrWhiteSpace(existingConfig)
            ? $"Request: {prompt}"
            : $"Request: {prompt}\n\nExisting Configuration:\n{existingConfig}";

        _logger.LogInformation("AI GenerateInfrastructure request — provider={Provider}, model={Model}",
            _config.Provider, GetModel());

        var responseJson = await SendChatRequestAsync(systemPrompt, userContent, ct);
        return ParseResponse(responseJson, () => new AiGenerateResult(
            "Failed to parse AI response.",
            "",
            new List<string>(),
            null));
    }

    public async Task<AiDriftResult> ExplainDriftAsync(string driftReportJson, string? terraformConfig, CancellationToken ct = default)
    {
        if (!IsEnabled())
        {
            return new AiDriftResult(
                "AI drift explanation is disabled or not configured.",
                "unknown",
                "update-config",
                new List<AiDriftDetail>());
        }

        var systemPrompt = @"You are an infrastructure expert. Given a drift report showing differences between expected and actual infrastructure state, explain why drift occurred, what likely caused it, and recommend an action. Return JSON with this exact structure:
{
  ""explanation"": ""overall explanation of the drift"",
  ""likelyCause"": ""most likely cause (e.g., manual change, external automation, provider update)"",
  ""recommendedAction"": ""accept|revert|update-config"",
  ""details"": [
    {
      ""resource"": ""resource address"",
      ""change"": ""what changed"",
      ""possibleReason"": ""why it might have changed""
    }
  ]
}
Return ONLY valid JSON, no markdown fences.";

        var userContent = BuildUserContent("Drift Report:", driftReportJson, "Terraform Configuration:", terraformConfig);

        _logger.LogInformation("AI ExplainDrift request — provider={Provider}, model={Model}",
            _config.Provider, GetModel());

        var responseJson = await SendChatRequestAsync(systemPrompt, userContent, ct);
        return ParseResponse(responseJson, () => new AiDriftResult(
            "Failed to parse AI response.",
            "unknown",
            "update-config",
            new List<AiDriftDetail>()));
    }

    public async Task<AiInfraAnalysisResult> AnalyzeInfrastructureAsync(
        string terraformConfig,
        string? stateJson,
        string? planJson,
        Dictionary<string, string> awsResources,
        CancellationToken ct = default)
    {
        if (!IsEnabled())
        {
            return new AiInfraAnalysisResult(
                "healthy",
                new List<AiCodeSuggestion>(),
                new List<AiSecurityFinding>(),
                new List<AiCostOptimization>(),
                new List<AiDriftItem>(),
                "AI analysis is disabled or not configured.");
        }

        var systemPrompt = @"You are an expert infrastructure architect and DevOps engineer. You have access to:
1. The Terraform configuration (HCL code)
2. The current Terraform state file
3. The latest plan output
4. A list of actual AWS resources discovered in the account

Your job is to provide a comprehensive analysis:
- Compare what's declared in config vs what's in state vs what actually exists in AWS
- Identify security vulnerabilities and suggest fixes WITH exact code changes
- Find cost optimization opportunities
- Detect orphaned resources (exist in AWS but not in config)
- Suggest architecture improvements
- Provide exact HCL code diffs for all suggestions

Return JSON with this exact structure:
{
  ""overallHealth"": ""healthy|attention-needed|critical"",
  ""codeSuggestions"": [
    { ""file"": ""filename.tf"", ""description"": ""what to change"", ""currentCode"": ""existing HCL"", ""suggestedCode"": ""improved HCL"", ""reason"": ""why"" }
  ],
  ""securityFindings"": [
    { ""severity"": ""critical|high|medium|low"", ""resource"": ""resource address"", ""issue"": ""description"", ""remediation"": ""how to fix"", ""codeFix"": ""optional HCL fix"" }
  ],
  ""costOptimizations"": [
    { ""resource"": ""resource address"", ""currentCost"": ""estimated current cost"", ""optimizedCost"": ""estimated optimized cost"", ""suggestion"": ""what to do"", ""codeChange"": ""optional HCL change"" }
  ],
  ""stateDiscrepancies"": [
    { ""resource"": ""resource address"", ""expectedState"": ""what config declares"", ""actualState"": ""what actually exists"", ""action"": ""import|update-config|destroy-orphan"", ""command"": ""optional terraform command"" }
  ],
  ""architectureNotes"": ""optional high-level architecture observations and suggestions""
}
Return ONLY valid JSON, no markdown fences.";

        var sb = new StringBuilder();
        sb.AppendLine("=== TERRAFORM CONFIGURATION ===");
        sb.AppendLine(terraformConfig);

        if (!string.IsNullOrWhiteSpace(stateJson))
        {
            sb.AppendLine();
            sb.AppendLine("=== TERRAFORM STATE ===");
            sb.AppendLine(stateJson);
        }

        if (!string.IsNullOrWhiteSpace(planJson))
        {
            sb.AppendLine();
            sb.AppendLine("=== LATEST PLAN OUTPUT ===");
            sb.AppendLine(planJson);
        }

        if (awsResources.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== ACTUAL AWS RESOURCES ===");
            foreach (var kvp in awsResources)
            {
                sb.AppendLine($"{kvp.Key}: {kvp.Value}");
            }
        }

        _logger.LogInformation("AI AnalyzeInfrastructure request — provider={Provider}, model={Model}",
            _config.Provider, GetModel());

        var responseJson = await SendChatRequestAsync(systemPrompt, sb.ToString(), ct);
        return ParseResponse(responseJson, () => new AiInfraAnalysisResult(
            "healthy",
            new List<AiCodeSuggestion>(),
            new List<AiSecurityFinding>(),
            new List<AiCostOptimization>(),
            new List<AiDriftItem>(),
            "Failed to parse AI response."));
    }

    public async Task<AiChatResponse> ChatAsync(string message, string? terraformConfig, string? stateJson, CancellationToken ct = default)
    {
        if (!IsEnabled())
        {
            return new AiChatResponse(
                "AI chat is disabled or not configured.",
                null,
                null);
        }

        var systemPrompt = @"You are an expert Terraform and AWS infrastructure assistant. The user will ask you questions about their infrastructure.
You have access to their Terraform configuration and state (if provided).
Answer questions clearly and helpfully. When relevant, provide exact HCL code suggestions.

Return JSON with this exact structure:
{
  ""response"": ""your helpful answer in markdown format"",
  ""suggestions"": [
    { ""file"": ""filename.tf"", ""description"": ""what to change"", ""currentCode"": ""existing code or empty string if new"", ""suggestedCode"": ""new HCL code"", ""reason"": ""why this change helps"" }
  ],
  ""actions"": [""optional list of terraform CLI commands the user could run""]
}
Return ONLY valid JSON, no markdown fences. The suggestions and actions arrays can be empty if not applicable.";

        var sb = new StringBuilder();
        sb.AppendLine($"User Question: {message}");

        if (!string.IsNullOrWhiteSpace(terraformConfig))
        {
            sb.AppendLine();
            sb.AppendLine("=== TERRAFORM CONFIGURATION ===");
            sb.AppendLine(terraformConfig);
        }

        if (!string.IsNullOrWhiteSpace(stateJson))
        {
            sb.AppendLine();
            sb.AppendLine("=== TERRAFORM STATE ===");
            sb.AppendLine(stateJson);
        }

        _logger.LogInformation("AI Chat request — provider={Provider}, model={Model}",
            _config.Provider, GetModel());

        var responseJson = await SendChatRequestAsync(systemPrompt, sb.ToString(), ct);
        return ParseResponse(responseJson, () => new AiChatResponse(
            "Failed to parse AI response. Please try again.",
            null,
            null));
    }

    // -----------------------------------------------------------------------
    // Agentic AI: Autonomous Actions
    // -----------------------------------------------------------------------

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, List<AgentExecutionResult>> _agentHistory = new();

    public static IReadOnlyList<AgentExecutionResult> GetAgentHistory(Guid workspaceId)
    {
        return _agentHistory.TryGetValue(workspaceId, out var history) ? history.AsReadOnly() : new List<AgentExecutionResult>().AsReadOnly();
    }

    public async Task<AgentExecutionResult> ExecuteAgentTaskAsync(AgentTask task, CancellationToken ct = default)
    {
        _logger.LogInformation("Agent task started: Type={TaskType}, WorkspaceId={WorkspaceId}, DryRun={DryRun}",
            task.TaskType, task.WorkspaceId, task.DryRun);

        if (!IsEnabled())
        {
            return new AgentExecutionResult(
                "failed",
                new List<AgentAction>(),
                new List<AgentAction>(),
                "AI agent is disabled or not configured.",
                "AI service not enabled");
        }

        try
        {
            // Resolve workspace working directory
            var isolatedDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces", task.WorkspaceId.ToString());
            var workingDir = Directory.Exists(isolatedDir) ? isolatedDir : null;

            if (workingDir is null)
            {
                return new AgentExecutionResult(
                    "failed",
                    new List<AgentAction>(),
                    new List<AgentAction>(),
                    "Workspace directory not found.",
                    $"No isolated directory found for workspace {task.WorkspaceId}");
            }

            // Read workspace context
            var contextBuilder = new StringBuilder();
            contextBuilder.AppendLine("=== WORKSPACE CONTEXT ===");
            contextBuilder.AppendLine($"WorkspaceId: {task.WorkspaceId}");
            contextBuilder.AppendLine($"WorkingDirectory: {workingDir}");
            contextBuilder.AppendLine();

            // Read .tf files
            var tfFiles = Directory.GetFiles(workingDir, "*.tf");
            contextBuilder.AppendLine("=== TERRAFORM CONFIGURATION ===");
            foreach (var tfFile in tfFiles)
            {
                contextBuilder.AppendLine($"--- {Path.GetFileName(tfFile)} ---");
                contextBuilder.AppendLine(await File.ReadAllTextAsync(tfFile, ct));
                contextBuilder.AppendLine();
            }

            // Read state
            var statePath = Path.Combine(workingDir, "terraform.tfstate");
            if (File.Exists(statePath))
            {
                contextBuilder.AppendLine("=== TERRAFORM STATE ===");
                contextBuilder.AppendLine(await File.ReadAllTextAsync(statePath, ct));
                contextBuilder.AppendLine();
            }

            // Read variables
            var tfvarsFiles = Directory.GetFiles(workingDir, "*.tfvars");
            if (tfvarsFiles.Length > 0)
            {
                contextBuilder.AppendLine("=== VARIABLES ===");
                foreach (var vf in tfvarsFiles)
                {
                    contextBuilder.AppendLine($"--- {Path.GetFileName(vf)} ---");
                    contextBuilder.AppendLine(await File.ReadAllTextAsync(vf, ct));
                    contextBuilder.AppendLine();
                }
            }

            // Read latest error if auto-fix
            if (task.TaskType == "auto-fix" && task.Parameters?.TryGetValue("errorMessage", out var errorMsg) == true)
            {
                contextBuilder.AppendLine("=== LATEST ERROR ===");
                contextBuilder.AppendLine(errorMsg);
                contextBuilder.AppendLine();
            }

            // Build the agent prompt
            var agentSystemPrompt = GetAgentSystemPrompt(task.TaskType);
            var userMessage = BuildAgentUserMessage(task, contextBuilder.ToString());

            _logger.LogInformation("Sending agent task to AI — TaskType={TaskType}, ContextSize={Size} chars",
                task.TaskType, contextBuilder.Length);

            var responseJson = await SendChatRequestAsync(agentSystemPrompt, userMessage, ct);
            var agentResponse = ParseAgentResponse(responseJson);

            if (agentResponse is null)
            {
                return new AgentExecutionResult(
                    "failed",
                    new List<AgentAction>(),
                    new List<AgentAction>(),
                    "Failed to get valid response from AI agent.",
                    "AI response could not be parsed");
            }

            // Execute actions if not dry run
            var actionsPerformed = new List<AgentAction>();
            var actionsPending = new List<AgentAction>();

            foreach (var action in agentResponse.Actions)
            {
                if (task.DryRun)
                {
                    actionsPending.Add(action with { Status = "pending" });
                    continue;
                }

                var executedAction = await ExecuteAgentActionAsync(action, workingDir, ct);
                actionsPerformed.Add(executedAction);
            }

            var status = task.DryRun ? "dry-run" :
                actionsPerformed.All(a => a.Status == "completed") ? "success" :
                actionsPerformed.Any(a => a.Status == "completed") ? "partial" : "failed";

            var result = new AgentExecutionResult(
                status,
                actionsPerformed,
                actionsPending,
                agentResponse.Summary,
                actionsPerformed.FirstOrDefault(a => a.Status == "failed")?.Output);

            // Store in history
            _agentHistory.AddOrUpdate(
                task.WorkspaceId,
                _ => new List<AgentExecutionResult> { result },
                (_, existing) => { existing.Add(result); return existing; });

            _logger.LogInformation("Agent task completed: Status={Status}, Performed={Performed}, Pending={Pending}",
                result.Status, actionsPerformed.Count, actionsPending.Count);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Agent task failed with exception: {Message}", ex.Message);
            return new AgentExecutionResult(
                "failed",
                new List<AgentAction>(),
                new List<AgentAction>(),
                $"Agent task failed: {ex.Message}",
                ex.Message);
        }
    }

    private async Task<AgentAction> ExecuteAgentActionAsync(AgentAction action, string workingDir, CancellationToken ct)
    {
        try
        {
            switch (action.Type)
            {
                case "file-edit":
                    return await ExecuteFileEditAsync(action, workingDir, ct);
                case "command":
                case "import":
                    return await ExecuteCommandAsync(action, workingDir, ct);
                case "notification":
                    _logger.LogInformation("Agent notification: {Description}", action.Description);
                    return action with { Status = "completed", Output = "Notification logged" };
                default:
                    return action with { Status = "skipped", Output = $"Unknown action type: {action.Type}" };
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to execute agent action: {Type} - {Description}", action.Type, action.Description);
            return action with { Status = "failed", Output = ex.Message };
        }
    }

    private async Task<AgentAction> ExecuteFileEditAsync(AgentAction action, string workingDir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(action.FilePath) || string.IsNullOrWhiteSpace(action.After))
        {
            return action with { Status = "failed", Output = "Missing filePath or after content" };
        }

        var fullPath = Path.GetFullPath(Path.Combine(workingDir, action.FilePath));
        if (!fullPath.StartsWith(Path.GetFullPath(workingDir), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException($"Path traversal blocked: {action.FilePath}");

        // Read existing content for audit
        string? existingContent = null;
        if (File.Exists(fullPath))
        {
            existingContent = await File.ReadAllTextAsync(fullPath, ct);
        }

        // If "before" is specified, do a targeted replacement; otherwise overwrite the file
        string newContent;
        if (!string.IsNullOrWhiteSpace(action.Before) && existingContent is not null)
        {
            if (!existingContent.Contains(action.Before))
            {
                return action with { Status = "failed", Output = "The 'before' content was not found in the file" };
            }
            newContent = existingContent.Replace(action.Before, action.After);
        }
        else
        {
            newContent = action.After;
        }

        await File.WriteAllTextAsync(fullPath, newContent, ct);
        _logger.LogInformation("Agent file-edit: {FilePath} modified ({BeforeLen} -> {AfterLen} chars)",
            action.FilePath, existingContent?.Length ?? 0, newContent.Length);

        return action with
        {
            Status = "completed",
            Before = existingContent ?? "(new file)",
            Output = $"File {action.FilePath} updated successfully"
        };
    }

    private async Task<AgentAction> ExecuteCommandAsync(AgentAction action, string workingDir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(action.Command))
        {
            return action with { Status = "failed", Output = "No command specified" };
        }

        // Security: only allow terraform commands
        var cmd = action.Command.Trim();
        if (!cmd.StartsWith("terraform ", StringComparison.OrdinalIgnoreCase))
        {
            return action with { Status = "failed", Output = "Only terraform commands are allowed for security" };
        }

        // Allowlist of safe terraform subcommands
        var allowedSubcommands = new[] { "plan", "validate", "fmt", "state list", "state show", "import", "providers", "output", "version" };
        var args = cmd["terraform ".Length..];
        var subcommand = args.Split(' ')[0];
        // Handle two-word subcommands like 'state list'
        var twoWord = args.Split(' ').Length > 1 ? $"{args.Split(' ')[0]} {args.Split(' ')[1]}" : "";
        if (!allowedSubcommands.Contains(subcommand) && !allowedSubcommands.Contains(twoWord))
            return action with { Status = "failed", Output = $"Terraform subcommand '{subcommand}' is not permitted. Allowed: {string.Join(", ", allowedSubcommands)}" };

        // Block dangerous flags
        var dangerousFlags = new[] { "-auto-approve", "--auto-approve", "-force", "--force", "-destroy", "--destroy" };
        if (dangerousFlags.Any(f => args.Contains(f, StringComparison.OrdinalIgnoreCase)))
            return action with { Status = "failed", Output = "Dangerous flags like -auto-approve or -force are not permitted" };

        // Block shell metacharacters in arguments
        var shellChars = new[] { '|', ';', '&', '$', '`', '(', ')', '{', '}', '<', '>' };
        if (args.Any(c => shellChars.Contains(c)))
            return action with { Status = "failed", Output = "Command contains prohibited characters" };

        _logger.LogInformation("Agent executing command: {Command} in {WorkingDir}", cmd, workingDir);

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "terraform",
            Arguments = cmd["terraform ".Length..],
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = System.Diagnostics.Process.Start(psi);
        if (process is null)
        {
            return action with { Status = "failed", Output = "Failed to start terraform process" };
        }

        var stdout = await process.StandardOutput.ReadToEndAsync(ct);
        var stderr = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        var output = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\nSTDERR: {stderr}";

        _logger.LogInformation("Agent command completed: ExitCode={ExitCode}, Output={OutputLen} chars",
            process.ExitCode, output.Length);

        return action with
        {
            Status = process.ExitCode == 0 ? "completed" : "failed",
            Output = output.Length > 5000 ? output[..5000] + "\n...(truncated)" : output
        };
    }

    private string GetAgentSystemPrompt(string taskType)
    {
        var basePrompt = @"You are an autonomous infrastructure agent. You have the ability to:
1. Read and modify Terraform configuration files
2. Run terraform commands (plan, apply, import, state rm)
3. Analyze AWS resource state
4. Make code changes to fix issues

You are given a task and workspace context. Determine the steps needed and execute them.
For each step, specify:
- type: ""command"" | ""file-edit"" | ""import"" | ""notification""
- description: what this step does
- command: the exact command to run (for command/import types)
- filePath + before + after: the exact file change (for file-edit type)

Return JSON:
{
  ""status"": ""success|partial|failed"",
  ""actions"": [
    { ""type"": ""file-edit"", ""description"": ""..."", ""filePath"": ""main.tf"", ""before"": ""old code"", ""after"": ""new code"", ""status"": ""completed"" },
    { ""type"": ""command"", ""description"": ""..."", ""command"": ""terraform import aws_s3_bucket.my_bucket my-bucket"", ""status"": ""completed"", ""output"": ""..."" }
  ],
  ""summary"": ""overall summary of what was done""
}
Return ONLY valid JSON, no markdown fences.";

        var taskSpecific = taskType switch
        {
            "auto-fix" => "\n\nTASK: Analyze the error message and terraform configuration. Determine the root cause and provide exact file edits to fix the issue. After fixing, suggest running 'terraform plan' to verify.",
            "auto-import" => "\n\nTASK: Compare the terraform state with the configuration. Identify resources that exist in AWS but are not in the state file. Generate terraform import commands for each missing resource.",
            "auto-optimize" => "\n\nTASK: Analyze the infrastructure for cost optimization. Identify resources using expensive instance types, over-provisioned storage, or missing cost-saving features (e.g., reserved instances, spot). Provide file edits to optimize costs.",
            "auto-secure" => "\n\nTASK: Scan all resources for security issues against AWS CIS benchmarks. Check for: public access, unencrypted storage, overly permissive IAM, missing logging, unencrypted transit. Provide exact file edits to fix each issue.",
            "auto-remediate" => "\n\nTASK: Analyze drift between configuration and actual state. For each drifted resource, either provide file edits to update config to match reality, OR provide terraform commands to revert reality to match config. Prefer updating config unless the drift is clearly unauthorized.",
            "custom" => "\n\nTASK: Follow the user's instruction exactly. Determine what changes are needed and provide the appropriate actions.",
            _ => "\n\nTASK: Analyze the workspace and determine the best course of action."
        };

        return basePrompt + taskSpecific;
    }

    private static string BuildAgentUserMessage(AgentTask task, string context)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Task Type: {task.TaskType}");

        if (!string.IsNullOrWhiteSpace(task.UserInstruction))
        {
            sb.AppendLine($"User Instruction: {task.UserInstruction}");
        }

        if (task.Parameters is not null && task.Parameters.Count > 0)
        {
            sb.AppendLine("Parameters:");
            foreach (var kvp in task.Parameters)
            {
                sb.AppendLine($"  {kvp.Key}: {kvp.Value}");
            }
        }

        sb.AppendLine();
        sb.AppendLine(context);

        return sb.ToString();
    }

    private AgentResponseDto? ParseAgentResponse(string? responseJson)
    {
        if (string.IsNullOrWhiteSpace(responseJson))
            return null;

        try
        {
            var cleaned = responseJson.Trim();
            if (cleaned.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned["```json".Length..];
            else if (cleaned.StartsWith("```"))
                cleaned = cleaned[3..];
            if (cleaned.EndsWith("```"))
                cleaned = cleaned[..^3];
            cleaned = cleaned.Trim();

            using var doc = JsonDocument.Parse(cleaned);
            var root = doc.RootElement;

            var actions = new List<AgentAction>();
            if (root.TryGetProperty("actions", out var actionsArray))
            {
                foreach (var actionEl in actionsArray.EnumerateArray())
                {
                    var type = actionEl.TryGetProperty("type", out var t) ? t.GetString() ?? "notification" : "notification";
                    var description = actionEl.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                    var command = actionEl.TryGetProperty("command", out var c) ? c.GetString() : null;
                    var filePath = actionEl.TryGetProperty("filePath", out var fp) ? fp.GetString() : null;
                    var before = actionEl.TryGetProperty("before", out var b) ? b.GetString() : null;
                    var after = actionEl.TryGetProperty("after", out var a) ? a.GetString() : null;
                    var status = actionEl.TryGetProperty("status", out var s) ? s.GetString() ?? "pending" : "pending";
                    var output = actionEl.TryGetProperty("output", out var o) ? o.GetString() : null;

                    actions.Add(new AgentAction(type, description, command, filePath, before, after, status, output));
                }
            }

            var summary = root.TryGetProperty("summary", out var sum) ? sum.GetString() ?? "" : "";

            return new AgentResponseDto(actions, summary);
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse agent response: {Response}", responseJson[..Math.Min(500, responseJson.Length)]);
            return null;
        }
    }

    private record AgentResponseDto(List<AgentAction> Actions, string Summary);

    // -----------------------------------------------------------------------
    // Internal helpers
    // -----------------------------------------------------------------------

    private bool IsEnabled()
    {
        if (!_config.Enabled)
        {
            _logger.LogDebug("AI service is disabled via configuration");
            return false;
        }

        var hasKey = _config.Provider.ToLowerInvariant() switch
        {
            "openai" => !string.IsNullOrWhiteSpace(_config.OpenAiApiKey),
            "anthropic" => !string.IsNullOrWhiteSpace(_config.AnthropicApiKey),
            _ => false
        };

        if (!hasKey)
        {
            _logger.LogWarning("AI service is enabled but no API key is configured for provider {Provider}", _config.Provider);
            return false;
        }

        return true;
    }

    private string GetModel() => _config.Provider.ToLowerInvariant() switch
    {
        "anthropic" => _config.AnthropicModel,
        _ => _config.OpenAiModel
    };

    private async Task<string?> SendChatRequestAsync(string systemPrompt, string userMessage, CancellationToken ct)
    {
        try
        {
            return _config.Provider.ToLowerInvariant() switch
            {
                "anthropic" => await SendAnthropicRequestAsync(systemPrompt, userMessage, ct),
                _ => await SendOpenAiRequestAsync(systemPrompt, userMessage, ct)
            };
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP error calling AI provider {Provider}: {Message}", _config.Provider, ex.Message);
            return null;
        }
        catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
        {
            _logger.LogError(ex, "Timeout calling AI provider {Provider}", _config.Provider);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error calling AI provider {Provider}: {Message}", _config.Provider, ex.Message);
            return null;
        }
    }

    private async Task<string?> SendOpenAiRequestAsync(string systemPrompt, string userMessage, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("OpenAI");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _config.OpenAiApiKey);

        var requestBody = new
        {
            model = _config.OpenAiModel,
            max_tokens = _config.MaxTokens,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userMessage }
            },
            temperature = 0.2
        };

        var json = JsonSerializer.Serialize(requestBody, JsonOptions);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        _logger.LogDebug("Sending OpenAI request to {Model}, payload size={Size} bytes",
            _config.OpenAiModel, json.Length);

        var response = await client.PostAsync("https://api.openai.com/v1/chat/completions", content, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("OpenAI API returned {StatusCode}: {Body}", response.StatusCode, errorBody);
            return null;
        }

        var responseBody = await response.Content.ReadAsStringAsync(ct);
        _logger.LogDebug("OpenAI response received, size={Size} bytes", responseBody.Length);

        using var doc = JsonDocument.Parse(responseBody);
        var choices = doc.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() == 0) return null;

        var messageContent = choices[0].GetProperty("message").GetProperty("content").GetString();
        return messageContent;
    }

    private async Task<string?> SendAnthropicRequestAsync(string systemPrompt, string userMessage, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("Anthropic");
        client.DefaultRequestHeaders.Add("x-api-key", _config.AnthropicApiKey);
        client.DefaultRequestHeaders.Add("anthropic-version", "2023-06-01");

        var requestBody = new
        {
            model = _config.AnthropicModel,
            max_tokens = _config.MaxTokens,
            system = systemPrompt,
            messages = new object[]
            {
                new { role = "user", content = userMessage }
            }
        };

        var json = JsonSerializer.Serialize(requestBody, JsonOptions);
        var content = new StringContent(json, Encoding.UTF8, "application/json");

        _logger.LogDebug("Sending Anthropic request to {Model}, payload size={Size} bytes",
            _config.AnthropicModel, json.Length);

        var response = await client.PostAsync("https://api.anthropic.com/v1/messages", content, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogError("Anthropic API returned {StatusCode}: {Body}", response.StatusCode, errorBody);
            return null;
        }

        var responseBody = await response.Content.ReadAsStringAsync(ct);
        _logger.LogDebug("Anthropic response received, size={Size} bytes", responseBody.Length);

        using var doc = JsonDocument.Parse(responseBody);
        var contentArray = doc.RootElement.GetProperty("content");
        if (contentArray.GetArrayLength() == 0) return null;

        var text = contentArray[0].GetProperty("text").GetString();
        return text;
    }

    private T ParseResponse<T>(string? responseJson, Func<T> fallback)
    {
        if (string.IsNullOrWhiteSpace(responseJson))
        {
            _logger.LogWarning("AI response was null or empty, returning fallback");
            return fallback();
        }

        try
        {
            // Strip markdown code fences if present
            var cleaned = responseJson.Trim();
            if (cleaned.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned["```json".Length..];
            }
            else if (cleaned.StartsWith("```"))
            {
                cleaned = cleaned[3..];
            }
            if (cleaned.EndsWith("```"))
            {
                cleaned = cleaned[..^3];
            }
            cleaned = cleaned.Trim();

            var result = JsonSerializer.Deserialize<T>(cleaned, JsonOptions);
            if (result is null)
            {
                _logger.LogWarning("AI response deserialized to null, returning fallback");
                return fallback();
            }
            return result;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse AI JSON response: {Response}", responseJson[..Math.Min(500, responseJson.Length)]);
            return fallback();
        }
    }

    private static string BuildUserContent(string label1, string content1, string label2, string? content2)
    {
        var sb = new StringBuilder();
        sb.AppendLine(label1);
        sb.AppendLine(content1);
        if (!string.IsNullOrWhiteSpace(content2))
        {
            sb.AppendLine();
            sb.AppendLine(label2);
            sb.AppendLine(content2);
        }
        return sb.ToString();
    }
}
