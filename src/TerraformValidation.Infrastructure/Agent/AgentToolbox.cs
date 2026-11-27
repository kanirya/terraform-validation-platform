using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Execution;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Infrastructure.Agent;

public sealed record AgentToolResult(string Content, bool IsError, IReadOnlyList<AgentFileChange>? Changes = null)
{
    public static AgentToolResult Error(string message) => new(message, true);
    public static AgentToolResult Ok(string content, AgentFileChange? change = null) =>
        new(content, false, change is null ? null : new[] { change });
}

public enum AgentGateKind { Allow, Approve, Deny }

/// <summary>Whether a tool call may run now, needs the user's approval, or is refused.</summary>
/// <param name="Risk">"files" (workspace files change), "state" (Terraform state changes) or "aws" (real AWS changes).</param>
public sealed record AgentToolGate(AgentGateKind Kind, string? Reason = null, string? Summary = null, string? Diff = null, string Risk = "files")
{
    public static readonly AgentToolGate Allowed = new(AgentGateKind.Allow);
    public static AgentToolGate Deny(string reason) => new(AgentGateKind.Deny, reason);
    public static AgentToolGate Ask(string summary, string? diff, string risk) => new(AgentGateKind.Approve, null, summary, diff, risk);
}

/// <summary>Everything a tool needs about the session's workspace, resolved once per agent turn.</summary>
public sealed class AgentToolContext
{
    public required AgentSession Session { get; init; }
    public required WorkspaceEntity Workspace { get; init; }
    public required string SourceDir { get; init; }
    public required ExecutionVariables Variables { get; init; }
    public required OutputScrubber Scrubber { get; init; }
    public bool LocalStack => Session.Target == AgentTargets.LocalStack;
}

/// <summary>
/// The tools the infrastructure agent can call: read, search and edit workspace files, run Terraform
/// (validate, plan, fmt, apply, import) in the platform's private working copy, and inspect the live
/// AWS account (or LocalStack) with the workspace's own credentials.
/// <list type="bullet">
/// <item>Every result is scrubbed of the workspace's secret values and of credential patterns before it
/// goes back to the model; Terraform state is only exposed redacted.</item>
/// <item>Edits are limited to Terraform files inside the workspace, never add local-exec/remote-exec or
/// external data sources, are backed up, and can be reverted.</item>
/// <item>Applying to real AWS requires AllowRealAwsApply, the user's apply permission and an explicit
/// approval of the exact saved plan.</item>
/// </list>
/// </summary>
public sealed partial class AgentToolbox
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DirectoryLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly PlatformDbContext _db;
    private readonly IVariableMerger _merger;
    private readonly IWorkspacePathResolver _paths;
    private readonly IAwsResourceScanner _scanner;
    private readonly IPlanAnalyzer _planAnalyzer;
    private readonly IWorkspaceService _workspaces;
    private readonly IAuditLogger _audit;
    private readonly AgentStore _store;
    private readonly AgentConfig _config;
    private readonly FeatureFlagsConfig _flags;
    private readonly ExecutionConfig _execution;
    private readonly LocalStackConfig _localStack;
    private readonly ILogger<AgentToolbox> _logger;

    public AgentToolbox(
        PlatformDbContext db,
        IVariableMerger merger,
        IWorkspacePathResolver paths,
        IAwsResourceScanner scanner,
        IPlanAnalyzer planAnalyzer,
        IWorkspaceService workspaces,
        IAuditLogger audit,
        AgentStore store,
        IOptions<AgentConfig> config,
        IOptions<FeatureFlagsConfig> flags,
        IOptions<ExecutionConfig> execution,
        IOptions<LocalStackConfig> localStack,
        ILogger<AgentToolbox> logger)
    {
        _db = db;
        _merger = merger;
        _paths = paths;
        _scanner = scanner;
        _planAnalyzer = planAnalyzer;
        _workspaces = workspaces;
        _audit = audit;
        _store = store;
        _config = config.Value;
        _flags = flags.Value;
        _execution = execution.Value;
        _localStack = localStack.Value;
        _logger = logger;
    }

    public bool AllowRealAwsApply => _flags.AllowRealAwsApply;
    public bool LocalStackEnabled => _flags.EnableLocalstack;

    // ------------------------------------------------------------------------------------------
    // Tool definitions
    // ------------------------------------------------------------------------------------------

    private static readonly HashSet<string> FileChangingTools = new() { "write_file", "edit_file", "delete_file", "terraform_fmt" };

    public static IReadOnlyList<AgentToolSpec> Specs { get; } = new[]
    {
        Tool("list_files", "List the files of the Terraform workspace (hidden folders such as .terraform are skipped).",
            P("path", "string", "Optional sub-folder, relative to the workspace root.")),
        Tool("read_file", "Read a file of the workspace. Secret values appear as [REDACTED]. Terraform state cannot be read here; use get_terraform_state.",
            P("path", "string", "File path relative to the workspace root, for example main.tf.", true),
            P("start_line", "integer", "First line to return (1-based). Default 1."),
            P("max_lines", "integer", "Maximum number of lines. Default 400.")),
        Tool("search_files", "Search the text of all workspace files. Returns matching lines as path:line: text.",
            P("query", "string", "Text to find (case-insensitive), or a regular expression when regex is true.", true),
            P("regex", "boolean", "Treat query as a regular expression."),
            P("file_extension", "string", "Only search files ending with this, for example .tf.")),
        Tool("write_file", "Create a Terraform file, or replace the whole content of one. Prefer edit_file for changes to existing files. Only .tf, .tfvars, .tf.json and .tfvars.json files can be written.",
            P("path", "string", "File path relative to the workspace root.", true),
            P("content", "string", "The complete new file content.", true)),
        Tool("edit_file", "Replace exact text in an existing workspace file. old_text must match the file exactly (including whitespace) and occur once unless replace_all is true.",
            P("path", "string", "File path relative to the workspace root.", true),
            P("old_text", "string", "The exact text to replace. Never include [REDACTED] placeholders.", true),
            P("new_text", "string", "The replacement text.", true),
            P("replace_all", "boolean", "Replace every occurrence.")),
        Tool("delete_file", "Delete a Terraform file from the workspace (it is backed up and can be restored).",
            P("path", "string", "File path relative to the workspace root.", true)),
        Tool("get_workspace_info", "Workspace name, environment, the agent's target (aws or localstack) and mode, the user's permissions, whether applying to real AWS is enabled, and the last saved plan."),
        Tool("get_recent_runs", "Recent platform runs of this workspace with status, errors and plan summary.",
            P("limit", "integer", "Number of runs (default 5, max 20).")),
        Tool("get_watch_findings", "Open findings of the AWS watcher for this workspace (drift, missing resources, security and cost issues)."),
        Tool("start_pipeline_run", "Start a full plan-only platform run (validate, static analysis, policies, plan, cost estimate). Returns the run id; use get_recent_runs to see the result later.",
            P("refresh_first", "boolean", "Refresh state from AWS before planning.")),
        Tool("get_terraform_state", "Terraform state of the current target with secrets redacted. Without an address: every resource address with its id, plus outputs. With an address: that resource's attributes.",
            P("address", "string", "Resource address, for example aws_s3_bucket.logs or module.vpc.aws_vpc.this.")),
        Tool("terraform_validate", "Run terraform init (when needed) and terraform validate on the workspace. Returns errors and warnings with file and line."),
        Tool("terraform_plan", "Run terraform plan against the current target and save the plan. Returns the changes. terraform_apply applies exactly this saved plan."),
        Tool("terraform_fmt", "Format the workspace's Terraform files with terraform fmt (changes are backed up and can be reverted)."),
        Tool("terraform_apply", "Apply the plan saved by the last terraform_plan to the current target. Real AWS always requires the user's approval; the plan must be re-created if files changed after it."),
        Tool("terraform_import", "Import an existing resource into the Terraform state. A matching resource block must exist in the configuration first.",
            P("address", "string", "Resource address in the configuration, for example aws_s3_bucket.logs.", true),
            P("id", "string", "The provider's import id, for example the bucket name or instance id.", true)),
        Tool("aws_list_resources", "List live resources in the target account (S3 buckets, DynamoDB tables, EC2 instances, IAM roles) and whether each is in this workspace's state."),
        Tool("aws_compare_state", "Compare the Terraform state with live AWS: drifted properties, resources missing from AWS, and live resources not in the state."),
        Tool("aws_security_audit", "Security audit of the live account: public S3 buckets, missing encryption, admin IAM roles, open trust policies and security groups open to the internet."),
        Tool("aws_cost_scan", "Cost scan of the live account: oversized or stopped instances, unattached volumes, buckets without lifecycle rules."),
        Tool("aws_describe", "Describe one live resource in detail.",
            P("resource_type", "string", "s3_bucket, ec2_instance, security_group, iam_role or dynamodb_table (aws_ prefixed Terraform types also work).", true),
            P("id", "string", "Bucket name, instance id, security group id or name, role name, or table name.", true)),
        Tool("aws_recent_changes", "Recent write API calls from CloudTrail: who changed what, and when. Use it to explain drift.",
            P("resource_name", "string", "Only events for this resource name or id."),
            P("hours", "integer", "How far back to look (default 24, max 168).")),
    };

    public static IReadOnlyList<string> ToolNames { get; } = Specs.Select(s => s.Name).ToList();

    private static (string Name, string Type, string Description, bool Required) P(string name, string type, string description, bool required = false) =>
        (name, type, description, required);

    private static AgentToolSpec Tool(string name, string description, params (string Name, string Type, string Description, bool Required)[] props)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var p in props)
        {
            properties[p.Name] = new JsonObject { ["type"] = p.Type, ["description"] = p.Description };
            if (p.Required) required.Add(p.Name);
        }
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0) schema["required"] = required;
        return new AgentToolSpec(name, description, schema);
    }

    // ------------------------------------------------------------------------------------------
    // Context
    // ------------------------------------------------------------------------------------------

    public async Task<AgentToolContext?> CreateContextAsync(AgentSession session, CancellationToken ct)
    {
        var workspace = await ExecutionVariableResolver.FindWorkspaceAsync(_db, session.WorkspaceId, null, ct);
        if (workspace is null) return null;
        var variables = await ExecutionVariableResolver.ResolveAsync(_merger, workspace, ct);
        return new AgentToolContext
        {
            Session = session,
            Workspace = workspace,
            SourceDir = _paths.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath),
            Variables = variables,
            Scrubber = ExecutionEnvironmentBuilder.ScrubberFor(variables),
        };
    }

    // ------------------------------------------------------------------------------------------
    // Gate: allow, ask for approval, or refuse
    // ------------------------------------------------------------------------------------------

    public async Task<AgentToolGate> CheckAsync(AgentToolContext ctx, AgentToolCall call, CancellationToken ct)
    {
        var session = ctx.Session;
        if (!ToolNames.Contains(call.Name))
            return AgentToolGate.Deny($"Unknown tool '{call.Name}'. Available tools: {string.Join(", ", ToolNames)}.");
        if (ctx.LocalStack && !_flags.EnableLocalstack && (call.Name.StartsWith("terraform_") || call.Name.StartsWith("aws_")))
            return AgentToolGate.Deny("LocalStack is disabled on this server (Platform:FeatureFlags:EnableLocalstack). Switch the session target to AWS.");

        if (FileChangingTools.Contains(call.Name))
        {
            if (!session.CanChangeFiles)
                return AgentToolGate.Deny("The user does not have 'apply' permission on this workspace, so files cannot be changed. Describe the change instead.");
            if (session.Mode == AgentModes.Auto) return AgentToolGate.Allowed;

            // Ask mode: show the exact change for approval.
            if (call.Name == "terraform_fmt")
            {
                var preview = await PreviewFmtAsync(ctx, ct);
                return preview.Error is not null ? AgentToolGate.Deny(preview.Error)
                    : preview.Diff is null ? AgentToolGate.Allowed // nothing to format
                    : AgentToolGate.Ask("Format the workspace's Terraform files (terraform fmt)", preview.Diff, "files");
            }
            var args = ParseArgs(call);
            if (args is null) return AgentToolGate.Deny("The tool arguments were not valid JSON.");
            var change = PrepareFileChange(ctx, call.Name, args);
            if (change.Error is not null) return AgentToolGate.Deny(change.Error);
            if (change.Before == change.After) return AgentToolGate.Allowed; // no-op, nothing to approve
            var (diff, stats) = AgentDiff.Unified(change.Before, change.After, change.RelativePath);
            var verb = change.Kind switch { "create" => "Create", "delete" => "Delete", _ => "Edit" };
            return AgentToolGate.Ask($"{verb} {change.RelativePath} (+{stats.Added} -{stats.Removed})", ScrubText(ctx, diff), "files");
        }

        switch (call.Name)
        {
            case "terraform_apply":
            {
                var plan = session.LastPlan;
                if (plan is null || plan.Target != session.Target)
                    return AgentToolGate.Deny("There is no saved plan for the current target. Run terraform_plan first.");
                if (plan.ConfigHash != ConfigHash(ctx.SourceDir))
                    return AgentToolGate.Deny("The Terraform files changed after the last plan. Run terraform_plan again before applying.");
                if (plan.Creates + plan.Updates + plan.Destroys == 0)
                    return AgentToolGate.Deny("The saved plan has no changes; there is nothing to apply.");

                var summary = $"Apply to {(ctx.LocalStack ? "LocalStack" : "REAL AWS")}: {plan.Creates} to add, {plan.Updates} to change, {plan.Destroys} to destroy";
                if (ctx.LocalStack)
                {
                    if (!session.CanChangeFiles)
                        return AgentToolGate.Deny("The user does not have 'apply' permission on this workspace.");
                    return session.Mode == AgentModes.Auto ? AgentToolGate.Allowed : AgentToolGate.Ask(summary, plan.Summary, "state");
                }
                if (!_flags.AllowRealAwsApply)
                {
                    await AuditAsync(ctx, "security_alert.agent_apply_blocked", "denied", new() { ["reason"] = "AllowRealAwsApply is disabled" });
                    return AgentToolGate.Deny("Applying to real AWS is disabled on this server (Platform:FeatureFlags:AllowRealAwsApply is false). " +
                                              "Tell the user the plan is ready and that an administrator must enable real applies, or switch the session to LocalStack.");
                }
                if (!session.CanApply)
                    return AgentToolGate.Deny("The user does not have 'apply' permission on this workspace.");
                return AgentToolGate.Ask(summary, plan.Summary, "aws");
            }
            case "terraform_import":
            {
                var args = ParseArgs(call);
                if (args is null) return AgentToolGate.Deny("The tool arguments were not valid JSON.");
                var error = ValidateImportArgs(args.Str("address"), args.Str("id"));
                if (error is not null) return AgentToolGate.Deny(error);
                if (!session.CanChangeFiles || (!ctx.LocalStack && !session.CanApply))
                    return AgentToolGate.Deny("The user does not have 'apply' permission on this workspace, so the state cannot be changed.");
                var summary = $"Import {args.Str("id")} into {args.Str("address")} ({(ctx.LocalStack ? "LocalStack state" : "the workspace's real Terraform state")})";
                if (ctx.LocalStack && session.Mode == AgentModes.Auto) return AgentToolGate.Allowed;
                return AgentToolGate.Ask(summary, null, "state");
            }
            default:
                return AgentToolGate.Allowed;
        }
    }

    // ------------------------------------------------------------------------------------------
    // Execution
    // ------------------------------------------------------------------------------------------

    public async Task<AgentToolResult> ExecuteAsync(AgentToolContext ctx, AgentToolCall call, CancellationToken ct)
    {
        var args = ParseArgs(call);
        if (args is null) return AgentToolResult.Error("The tool arguments were not valid JSON. Send a JSON object.");
        try
        {
            var result = call.Name switch
            {
                "list_files" => ListFiles(ctx, args),
                "read_file" => ReadFile(ctx, args),
                "search_files" => SearchFiles(ctx, args),
                "write_file" or "edit_file" or "delete_file" => ApplyFileChange(ctx, call.Name, args),
                "get_workspace_info" => await GetWorkspaceInfoAsync(ctx, ct),
                "get_recent_runs" => await GetRecentRunsAsync(ctx, args, ct),
                "get_watch_findings" => GetWatchFindings(ctx),
                "start_pipeline_run" => await StartPipelineRunAsync(ctx, args, ct),
                "get_terraform_state" => GetTerraformState(ctx, args),
                "terraform_validate" => await TerraformValidateAsync(ctx, ct),
                "terraform_plan" => await TerraformPlanAsync(ctx, ct),
                "terraform_fmt" => await TerraformFmtAsync(ctx, ct),
                "terraform_apply" => await TerraformApplyAsync(ctx, ct),
                "terraform_import" => await TerraformImportAsync(ctx, args, ct),
                "aws_list_resources" => await AwsListResourcesAsync(ctx, ct),
                "aws_compare_state" => await AwsCompareStateAsync(ctx, ct),
                "aws_security_audit" => await AwsSecurityAuditAsync(ctx, ct),
                "aws_cost_scan" => await AwsCostScanAsync(ctx, ct),
                "aws_describe" => await AwsDescribeAsync(ctx, args, ct),
                "aws_recent_changes" => await AwsRecentChangesAsync(ctx, args, ct),
                _ => AgentToolResult.Error($"Unknown tool '{call.Name}'."),
            };
            return result with { Content = Finish(ctx, result.Content) };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Agent tool {Tool} failed", call.Name);
            return AgentToolResult.Error(Finish(ctx, $"{call.Name} failed: {ex.Message}"));
        }
    }

    /// <summary>Scrubs and bounds text before it goes back to the model.</summary>
    private string Finish(AgentToolContext ctx, string text) =>
        AiContextRedactor.Truncate(ScrubText(ctx, text), Math.Max(2000, _config.MaxToolResultChars), "tool result");

    internal static string ScrubText(AgentToolContext ctx, string text) => ctx.Scrubber.Scrub(AiContextRedactor.Scrub(text));

    // ------------------------------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------------------------------

    internal sealed class ToolArgs
    {
        private readonly JsonElement _root;
        public ToolArgs(JsonElement root) => _root = root;

        public string? Str(string name) =>
            _root.ValueKind == JsonValueKind.Object && _root.TryGetProperty(name, out var v)
                ? v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString(),
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    _ => v.GetRawText(),
                }
                : null;

        public int? Int(string name)
        {
            if (_root.ValueKind != JsonValueKind.Object || !_root.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
            return v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var j) ? j : null;
        }

        public bool Bool(string name)
        {
            if (_root.ValueKind != JsonValueKind.Object || !_root.TryGetProperty(name, out var v)) return false;
            return v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b) && b);
        }
    }

    internal static ToolArgs? ParseArgs(AgentToolCall call)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson);
            return new ToolArgs(doc.RootElement.Clone());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly string[] HashedExtensions = { ".tf", ".tfvars", ".tf.json", ".tfvars.json", ".hcl" };

    /// <summary>Hash of every Terraform file of the workspace (hidden folders and platform files excluded).</summary>
    internal static string ConfigHash(string sourceDir)
    {
        using var sha = SHA256.Create();
        var files = EnumerateWorkspaceFiles(sourceDir)
            .Where(f => HashedExtensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            .Select(f => Path.GetRelativePath(sourceDir, f).Replace('\\', '/'))
            .OrderBy(f => f, StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (var rel in files)
        {
            sb.Append(rel).Append('\n');
            try { sb.Append(Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(Path.Combine(sourceDir, rel))))); }
            catch (IOException) { sb.Append("unreadable"); }
            sb.Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>Workspace files, skipping hidden folders, node_modules and platform-generated files.</summary>
    internal static IEnumerable<string> EnumerateWorkspaceFiles(string root)
    {
        if (!Directory.Exists(root)) yield break;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            string[] files, dirs;
            try
            {
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch (Exception) { continue; }
            foreach (var f in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(f);
                if (name.StartsWith('.') || name.StartsWith("_platform_", StringComparison.OrdinalIgnoreCase)) continue;
                yield return f;
            }
            foreach (var d in dirs.OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith('.') || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                pending.Push(d);
            }
        }
    }

    private static string Json(object value) => JsonSerializer.Serialize(value, Indented);

    private async Task AuditAsync(AgentToolContext ctx, string operation, string outcome, Dictionary<string, object>? details = null)
    {
        try
        {
            details ??= new();
            details["workspaceId"] = ctx.Workspace.Id.ToString();
            details["agentSessionId"] = ctx.Session.Id.ToString();
            details["target"] = ctx.Session.Target;
            await _audit.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                Timestamp = DateTime.UtcNow,
                UserId = ctx.Session.UserId,
                Operation = operation,
                TargetEnvironment = ctx.Workspace.EnvironmentName,
                Outcome = outcome,
                Details = details,
                OrganizationId = ctx.Workspace.OrganizationId,
                ResourceType = "workspace",
                ResourceId = ctx.Workspace.Id.ToString(),
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not write the audit entry {Operation}", operation);
        }
    }
}
