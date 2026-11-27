using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Analysis;
using TerraformValidation.Infrastructure.Execution;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Infrastructure.Agent;

public sealed partial class AgentToolbox
{
    private const int MaxPlanTextChars = 7000;

    public static string TrackingKey(Guid sessionId) => $"agent:{sessionId:N}";

    // ------------------------------------------------------------------------------------------
    // Terraform working copy
    // ------------------------------------------------------------------------------------------

    /// <summary>A prepared working copy with its environment; disposing releases the directory lock.</summary>
    private sealed class TerraformWorkspace : IDisposable
    {
        public required string Directory { get; init; }
        public required ExecutionEnvironment Env { get; init; }
        public required TerraformStageRunner Runner { get; init; }
        public required SemaphoreSlim Gate { get; init; }

        public void Dispose()
        {
            Env.Dispose();
            Gate.Release();
        }
    }

    private string WorkingDirectory(AgentToolContext ctx) =>
        TerraformWorkingDirectory.PathFor(TerraformWorkingDirectory.Root(_execution), ctx.Workspace.Id, Guid.Empty, ctx.LocalStack);

    /// <summary>
    /// Mirrors the workspace into the platform's working copy (the same one platform runs use, so
    /// providers are reused and LocalStack state is shared) and builds the Terraform environment.
    /// </summary>
    private async Task<(TerraformWorkspace? Workspace, string? Error)> OpenTerraformAsync(AgentToolContext ctx, CancellationToken ct)
    {
        if (!Directory.Exists(ctx.SourceDir))
            return (null, $"The workspace directory does not exist: {ctx.SourceDir}");
        var dir = WorkingDirectory(ctx);
        var gate = DirectoryLocks.GetOrAdd(dir, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(TimeSpan.FromMinutes(5), ct))
            return (null, "Another Terraform operation is running in this workspace. Try again in a moment.");
        try
        {
            TerraformWorkingDirectory.Prepare(ctx.SourceDir, dir, ctx.LocalStack, _localStack);
            var env = ExecutionEnvironmentBuilder.Build(ctx.Variables, ctx.LocalStack ? ExecutionMode.LocalApply : ExecutionMode.PlanOnly,
                _flags, _localStack, $"agent-{ctx.Session.Id:N}-{Guid.NewGuid():N}"[..48]);
            env.Variables["TF_CLI_ARGS_init"] = "-backend=false";
            var runner = new TerraformStageRunner(_execution.TerraformPath, dir, env, new List<ExecutionLogEntry>(), Guid.NewGuid(),
                TrackingKey(ctx.Session.Id), _logger);
            return (new TerraformWorkspace { Directory = dir, Env = env, Runner = runner, Gate = gate }, null);
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    private static readonly string[] InitHints =
    {
        "terraform init", "Module not installed", "Missing required provider", "Inconsistent dependency lock file",
        "Required plugins are not installed", "module is not yet installed", "Backend initialization required",
    };

    private static bool NeedsInit(ProcessRunResult r) =>
        InitHints.Any(h => r.Stderr.Contains(h, StringComparison.OrdinalIgnoreCase) || r.Stdout.Contains(h, StringComparison.OrdinalIgnoreCase));

    private async Task<ProcessRunResult?> InitAsync(TerraformWorkspace tf, bool force, CancellationToken ct)
    {
        if (!force && Directory.Exists(Path.Combine(tf.Directory, ".terraform"))) return null;
        return await tf.Runner.RunAsync("init", new[] { "init", "-input=false", "-no-color" }, _execution.DefaultTimeoutMs, ct, logStdout: false);
    }

    /// <summary>Runs a command, initialising first when needed and once more when Terraform asks for it.</summary>
    private async Task<(ProcessRunResult Result, ProcessRunResult? FailedInit)> RunWithInitAsync(
        TerraformWorkspace tf, string stage, string[] args, int timeoutMs, CancellationToken ct)
    {
        var init = await InitAsync(tf, force: false, ct);
        if (init is { Succeeded: false }) return (init, init);
        var result = await tf.Runner.RunAsync(stage, args, timeoutMs, ct, logStdout: false);
        if (!result.Succeeded && NeedsInit(result))
        {
            init = await InitAsync(tf, force: true, ct);
            if (init is { Succeeded: false }) return (init, init);
            result = await tf.Runner.RunAsync(stage, args, timeoutMs, ct, logStdout: false);
        }
        return (result, null);
    }

    private static string Output(ProcessRunResult r) =>
        (r.Stdout + (string.IsNullOrWhiteSpace(r.Stderr) ? "" : "\n" + r.Stderr)).Trim();

    private static string Tail(string text, int max) =>
        text.Length <= max ? text : "...(earlier output omitted)\n" + text[^max..];

    private static string Failure(string what, ProcessRunResult r) =>
        r.TimedOut ? $"{what} timed out and was stopped."
        : r.Cancelled ? $"{what} was cancelled."
        : $"{what} failed (exit code {r.ExitCode}):\n{Tail(Output(r), 6000)}";

    // ------------------------------------------------------------------------------------------
    // State
    // ------------------------------------------------------------------------------------------

    private string StatePath(AgentToolContext ctx)
    {
        if (ctx.LocalStack) return Path.Combine(WorkingDirectory(ctx), "terraform.tfstate");
        var source = Path.Combine(ctx.SourceDir, "terraform.tfstate");
        return File.Exists(source) ? source : Path.Combine(WorkingDirectory(ctx), "terraform.tfstate");
    }

    private AgentToolResult GetTerraformState(AgentToolContext ctx, ToolArgs args)
    {
        var path = StatePath(ctx);
        var where = ctx.LocalStack ? "LocalStack" : "AWS";
        if (!File.Exists(path))
            return AgentToolResult.Ok($"There is no Terraform state for the {where} target yet (nothing has been applied or imported).");
        var redacted = AiContextRedactor.RedactState(File.ReadAllText(path), int.MaxValue);
        if (redacted is null || JsonNode.Parse(redacted) is not JsonObject state)
            return AgentToolResult.Error("The state file could not be parsed.");

        var address = args.Str("address")?.Trim();
        var entries = new List<(string Address, string Type, string Id, JsonNode? Attributes)>();
        foreach (var resource in state["resources"] as JsonArray ?? new JsonArray())
        {
            if (resource is null) continue;
            var mode = resource["mode"]?.GetValue<string>();
            var type = resource["type"]?.GetValue<string>() ?? "";
            var name = resource["name"]?.GetValue<string>() ?? "";
            var module = resource["module"]?.GetValue<string>();
            var baseAddress = (module is null ? "" : module + ".") + (mode == "data" ? "data." : "") + $"{type}.{name}";
            foreach (var instance in resource["instances"] as JsonArray ?? new JsonArray())
            {
                var indexKey = instance?["index_key"];
                var suffix = indexKey is null ? "" : indexKey.GetValueKind() == JsonValueKind.String ? $"[\"{indexKey.GetValue<string>()}\"]" : $"[{indexKey.ToJsonString()}]";
                var attributes = instance?["attributes"];
                entries.Add((baseAddress + suffix, type, attributes?["id"]?.ToString() ?? "", attributes));
            }
        }

        if (string.IsNullOrEmpty(address))
        {
            var sb = new StringBuilder($"State for the {where} target: {entries.Count} resource instances (serial {state["serial"]}, terraform {state["terraform_version"]}).\n");
            foreach (var e in entries) sb.AppendLine($"{e.Address}  id={e.Id}");
            if (state["outputs"] is JsonObject outputs && outputs.Count > 0)
            {
                sb.AppendLine("Outputs:");
                foreach (var (name, output) in outputs) sb.AppendLine($"  {name} = {output?["value"]?.ToJsonString()}");
            }
            return AgentToolResult.Ok(sb.ToString().TrimEnd());
        }

        var matches = entries.Where(e => e.Address == address || e.Address.StartsWith(address + "[", StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
            return AgentToolResult.Error($"{address} is not in the state. Addresses in the state: {string.Join(", ", entries.Take(40).Select(e => e.Address))}");
        var result = new StringBuilder();
        foreach (var m in matches)
        {
            result.AppendLine($"# {m.Address} (secret values redacted)");
            result.AppendLine(m.Attributes?.ToJsonString(Indented) ?? "{}");
        }
        return AgentToolResult.Ok(result.ToString().TrimEnd());
    }

    // ------------------------------------------------------------------------------------------
    // validate / plan / apply / import / fmt
    // ------------------------------------------------------------------------------------------

    private async Task<AgentToolResult> TerraformValidateAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var (tf, error) = await OpenTerraformAsync(ctx, ct);
        if (tf is null) return AgentToolResult.Error(error!);
        using (tf)
        {
            var (result, failedInit) = await RunWithInitAsync(tf, "validate", new[] { "validate", "-json", "-no-color" }, _execution.DefaultTimeoutMs, ct);
            if (failedInit is not null) return AgentToolResult.Error(Failure("terraform init", failedInit));
            return FormatValidate(result);
        }
    }

    internal static AgentToolResult FormatValidate(ProcessRunResult result)
    {
        JsonNode? json = null;
        try { json = JsonNode.Parse(result.Stdout); } catch (JsonException) { }
        if (json is null)
            return result.Succeeded ? AgentToolResult.Ok("The configuration is valid.") : AgentToolResult.Error(Failure("terraform validate", result));

        var valid = json["valid"]?.GetValue<bool>() == true;
        var sb = new StringBuilder(valid ? "The configuration is valid." : "The configuration is NOT valid.");
        foreach (var d in json["diagnostics"] as JsonArray ?? new JsonArray())
        {
            var range = d?["range"];
            var location = range is null ? "" : $" ({range["filename"]}:{range["start"]?["line"]})";
            sb.Append($"\n- {d?["severity"]}{location}: {d?["summary"]}");
            var detail = d?["detail"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(detail)) sb.Append($"\n  {detail.Replace("\n", "\n  ")}");
        }
        return valid ? AgentToolResult.Ok(sb.ToString()) : AgentToolResult.Error(sb.ToString());
    }

    private string PlanFileName(AgentToolContext ctx) => $"tfplan-agent-{ctx.Session.Id:N}";

    private async Task<AgentToolResult> TerraformPlanAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var hash = ConfigHash(ctx.SourceDir);
        var (tf, error) = await OpenTerraformAsync(ctx, ct);
        if (tf is null) return AgentToolResult.Error(error!);
        using (tf)
        {
            var planFile = PlanFileName(ctx);
            var (plan, failedInit) = await RunWithInitAsync(tf, "plan",
                new[] { "plan", "-input=false", "-no-color", $"-out={planFile}" }, _execution.DefaultTimeoutMs, ct);
            if (failedInit is not null) return AgentToolResult.Error(Failure("terraform init", failedInit));
            if (!plan.Succeeded)
            {
                lock (ctx.Session) ctx.Session.LastPlan = null;
                return AgentToolResult.Error(Failure("terraform plan", plan));
            }

            var show = await tf.Runner.RunAsync("show", new[] { "show", "-json", "-no-color", planFile }, _execution.DefaultTimeoutMs, ct, logStdout: false);
            var summary = new StringBuilder();
            int creates = 0, updates = 0, destroys = 0;
            if (show.Succeeded)
            {
                try
                {
                    var masked = PlanSensitiveValueMasker.Mask(show.Stdout) ?? show.Stdout;
                    using var doc = JsonDocument.Parse(masked);
                    var analysis = _planAnalyzer.Analyze(doc);
                    creates = analysis.Summary.Creates;
                    updates = analysis.Summary.Updates;
                    destroys = analysis.Summary.Destroys;
                    summary.AppendLine($"Plan: {creates} to add, {updates} to change, {destroys} to destroy. Overall risk: {analysis.OverallRiskLevel}.");
                    foreach (var change in analysis.ResourceChanges.Where(c => c.ChangeType is not ("no-op" or "NoOp" or "read")))
                    {
                        summary.Append($"- {change.ChangeType} {change.Address} (risk {change.RiskLevel})");
                        if (change.RiskReasons.Count > 0) summary.Append(": " + string.Join("; ", change.RiskReasons));
                        summary.AppendLine();
                    }
                    foreach (var drift in analysis.DriftIndicators)
                        summary.AppendLine($"- drift detected on {drift.Address}: {drift.Description}");
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not analyse the agent's plan");
                }
            }
            if (summary.Length == 0)
            {
                var m = Regex.Match(plan.Stdout, @"Plan: (\d+) to add, (\d+) to change, (\d+) to destroy");
                if (m.Success)
                {
                    creates = int.Parse(m.Groups[1].Value);
                    updates = int.Parse(m.Groups[2].Value);
                    destroys = int.Parse(m.Groups[3].Value);
                }
                summary.AppendLine(m.Success ? m.Value + "." : "No changes. The infrastructure matches the configuration.");
            }

            var summaryText = ScrubText(ctx, summary.ToString().TrimEnd());
            lock (ctx.Session)
            {
                ctx.Session.LastPlan = new AgentPlanInfo
                {
                    Target = ctx.Session.Target,
                    PlanFile = planFile,
                    ConfigHash = hash,
                    Summary = summaryText,
                    Creates = creates,
                    Updates = updates,
                    Destroys = destroys,
                };
            }

            var target = ctx.LocalStack ? "LocalStack" : "AWS";
            var next = creates + updates + destroys == 0 ? ""
                : ctx.LocalStack || _flags.AllowRealAwsApply ? "\nThe plan is saved; terraform_apply applies exactly this plan."
                : "\nThe plan is saved. Applying to real AWS is disabled on this server, so it cannot be applied by the agent.";
            return AgentToolResult.Ok($"Target: {target}\n{summaryText}{next}\n\nterraform plan output:\n{Tail(StripRefreshNoise(plan.Stdout), MaxPlanTextChars)}");
        }
    }

    /// <summary>Drops the "Refreshing state..." lines that make plan output long without adding information.</summary>
    private static string StripRefreshNoise(string planText) =>
        string.Join('\n', planText.Replace("\r\n", "\n").Split('\n').Where(l => !l.Contains(": Refreshing state...") && !l.Contains(": Reading...") && !l.Contains(": Read complete after"))).Trim();

    private async Task<AgentToolResult> TerraformApplyAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var plan = ctx.Session.LastPlan;
        if (plan is null || plan.Target != ctx.Session.Target)
            return AgentToolResult.Error("There is no saved plan for the current target. Run terraform_plan first.");
        if (plan.ConfigHash != ConfigHash(ctx.SourceDir))
            return AgentToolResult.Error("The Terraform files changed after the last plan. Run terraform_plan again.");
        if (!ctx.LocalStack && (!_flags.AllowRealAwsApply || !ctx.Session.CanApply))
            return AgentToolResult.Error("Applying to real AWS is not allowed for this session.");

        var lockOwner = $"agent-{ctx.Session.Id:N}"; // workspaces.locked_by is varchar(40)
        var locked = false;
        if (!ctx.LocalStack && _flags.EnableWorkspaceLocking)
        {
            locked = await _db.Workspaces
                .Where(w => w.Id == ctx.Workspace.Id && !w.IsLocked)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(w => w.IsLocked, true)
                    .SetProperty(w => w.LockedBy, lockOwner)
                    .SetProperty(w => w.LockedAt, DateTime.UtcNow), ct) == 1;
            if (!locked) return AgentToolResult.Error("The workspace is locked by another operation (a run, apply or destroy). Try again later.");
        }

        try
        {
            var (tf, error) = await OpenTerraformAsync(ctx, ct);
            if (tf is null) return AgentToolResult.Error(error!);
            using (tf)
            {
                if (!File.Exists(Path.Combine(tf.Directory, plan.PlanFile)))
                {
                    lock (ctx.Session) ctx.Session.LastPlan = null;
                    return AgentToolResult.Error("The saved plan file is gone. Run terraform_plan again.");
                }
                if (!ctx.LocalStack) await AuditAsync(ctx, "agent.apply.started", "success", new() { ["plan"] = plan.Summary });

                // Untracked and not cancellable: Stop must never kill an apply half-way (partial state).
                var applyRunner = new TerraformStageRunner(_execution.TerraformPath, tf.Directory, tf.Env, new List<ExecutionLogEntry>(), Guid.NewGuid(), null, _logger);
                var result = await applyRunner.RunAsync("apply", new[] { "apply", "-input=false", "-no-color", plan.PlanFile },
                    _execution.ApplyTimeoutMs, CancellationToken.None, logStdout: false);
                try { File.Delete(Path.Combine(tf.Directory, plan.PlanFile)); } catch { /* best effort */ }
                lock (ctx.Session) ctx.Session.LastPlan = null;

                if (result.Succeeded && !ctx.LocalStack)
                {
                    try { TerraformWorkingDirectory.SyncStateBack(tf.Directory, ctx.SourceDir); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Could not copy state back after the agent's apply"); }
                }
                if (!ctx.LocalStack)
                    await AuditAsync(ctx, "agent.apply.completed", result.Succeeded ? "success" : "failed");

                return result.Succeeded
                    ? AgentToolResult.Ok($"Apply to {(ctx.LocalStack ? "LocalStack" : "AWS")} succeeded.\n{Tail(Output(result), 5000)}")
                    : AgentToolResult.Error(Failure("terraform apply", result));
            }
        }
        finally
        {
            if (locked)
            {
                try
                {
                    await _db.Workspaces
                        .Where(w => w.Id == ctx.Workspace.Id && w.LockedBy == lockOwner)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(w => w.IsLocked, false)
                            .SetProperty(w => w.LockedBy, (string?)null)
                            .SetProperty(w => w.LockedAt, (DateTime?)null), CancellationToken.None);
                }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not unlock workspace {WorkspaceId}", ctx.Workspace.Id); }
            }
        }
    }

    private static readonly Regex ImportAddress = new(
        @"^(module\.[A-Za-z0-9_-]+(\[[^\]\s]{1,80}\])?\.)*[A-Za-z][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_-]*(\[[^\]\s]{1,80}\])?$", RegexOptions.Compiled);

    internal static string? ValidateImportArgs(string? address, string? id)
    {
        if (string.IsNullOrWhiteSpace(address) || !ImportAddress.IsMatch(address.Trim()))
            return "address must be a resource address such as aws_s3_bucket.logs or module.net.aws_vpc.main.";
        if (string.IsNullOrWhiteSpace(id) || id.Length > 2048 || id.StartsWith('-') || id.Any(char.IsControl))
            return "id must be the provider's import id (for example a bucket name or instance id).";
        return null;
    }

    private async Task<AgentToolResult> TerraformImportAsync(AgentToolContext ctx, ToolArgs args, CancellationToken ct)
    {
        var address = args.Str("address")?.Trim();
        var id = args.Str("id")?.Trim();
        var invalid = ValidateImportArgs(address, id);
        if (invalid is not null) return AgentToolResult.Error(invalid);
        if (!ctx.Session.CanChangeFiles || (!ctx.LocalStack && !ctx.Session.CanApply))
            return AgentToolResult.Error("The user does not have 'apply' permission on this workspace.");

        var (tf, error) = await OpenTerraformAsync(ctx, ct);
        if (tf is null) return AgentToolResult.Error(error!);
        using (tf)
        {
            var (result, failedInit) = await RunWithInitAsync(tf, "import",
                new[] { "import", "-input=false", "-no-color", address!, id! }, _execution.DefaultTimeoutMs, ct);
            if (failedInit is not null) return AgentToolResult.Error(Failure("terraform init", failedInit));
            lock (ctx.Session) ctx.Session.LastPlan = null; // the state changed, so an earlier plan is stale

            if (result.Succeeded && !ctx.LocalStack)
            {
                TerraformWorkingDirectory.SyncStateBack(tf.Directory, ctx.SourceDir);
                await AuditAsync(ctx, "agent.import", "success", new() { ["address"] = address!, ["id"] = id! });
            }
            return result.Succeeded
                ? AgentToolResult.Ok($"Imported {id} into {address}. Run terraform_plan to check that the configuration matches the imported resource.\n{Tail(Output(result), 3000)}")
                : AgentToolResult.Error(Failure("terraform import", result));
        }
    }

    /// <summary>The Terraform files fmt may change (relative paths, hidden and platform files excluded).</summary>
    private static List<string> FormattableFiles(string sourceDir) =>
        EnumerateWorkspaceFiles(sourceDir)
            .Where(f => f.EndsWith(".tf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".tfvars", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(sourceDir, f))
            .ToList();

    private Dictionary<string, string> FmtEnvironment() => new()
    {
        ["TF_IN_AUTOMATION"] = "true",
        ["CHECKPOINT_DISABLE"] = "1",
    };

    private async Task<(string? Diff, string? Error)> PreviewFmtAsync(AgentToolContext ctx, CancellationToken ct)
    {
        var files = FormattableFiles(ctx.SourceDir);
        if (files.Count == 0) return (null, null);
        var result = await TerraformProcessRunner.RunAsync(_execution.TerraformPath,
            new[] { "fmt", "-check", "-diff", "-no-color" }.Concat(files), ctx.SourceDir, FmtEnvironment(), timeoutMs: 120_000, ct: ct);
        if (result.ExitCode == 0) return (null, null);
        if (string.IsNullOrWhiteSpace(result.Stdout)) return (null, Failure("terraform fmt", result));
        return (ScrubText(ctx, result.Stdout), null);
    }

    private async Task<AgentToolResult> TerraformFmtAsync(AgentToolContext ctx, CancellationToken ct)
    {
        if (!ctx.Session.CanChangeFiles) return AgentToolResult.Error("The user does not have 'apply' permission on this workspace.");
        var files = FormattableFiles(ctx.SourceDir);
        if (files.Count == 0) return AgentToolResult.Ok("There are no Terraform files to format.");

        var before = files.ToDictionary(f => f, f => File.ReadAllText(Path.Combine(ctx.SourceDir, f)));
        var result = await TerraformProcessRunner.RunAsync(_execution.TerraformPath,
            new[] { "fmt", "-no-color", "-list=true" }.Concat(files), ctx.SourceDir, FmtEnvironment(), timeoutMs: 120_000, ct: ct);
        if (!result.Succeeded) return AgentToolResult.Error(Failure("terraform fmt", result));

        var changed = new List<AgentFileChange>();
        foreach (var (rel, original) in before)
        {
            var full = Path.Combine(ctx.SourceDir, rel);
            var now = File.ReadAllText(full);
            if (now == original) continue;
            // Record the change against the original content (restore it first so the backup is exact).
            File.WriteAllText(full, original);
            changed.Add(RecordAndWrite(ctx, full, rel.Replace('\\', '/'), original, now, "format"));
        }
        if (changed.Count == 0) return AgentToolResult.Ok("All files were already formatted.");
        return new AgentToolResult($"Formatted {changed.Count} file(s): {string.Join(", ", changed.Select(c => c.Path))}", false, changed);
    }
}
