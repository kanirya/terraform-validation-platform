using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Infrastructure.Agent;

public sealed partial class AgentToolbox
{
    private const long MaxReadableBytes = 2 * 1024 * 1024;
    private const int DefaultReadLines = 400;
    private const int MaxSearchMatches = 100;
    private const int MaxListedFiles = 500;

    internal sealed record PreparedChange(string? FullPath, string RelativePath, string? Before, string? After, string Kind, string? Error)
    {
        public static PreparedChange Fail(string relativePath, string error) => new(null, relativePath, null, null, "edit", error);
    }

    // ------------------------------------------------------------------------------------------
    // Reading
    // ------------------------------------------------------------------------------------------

    /// <summary>Resolves a path the agent may read: inside the workspace and not in a hidden folder.</summary>
    internal static string? ResolveReadablePath(string root, string? relativePath, out string? error)
    {
        error = null;
        var rel = string.IsNullOrWhiteSpace(relativePath) ? "." : relativePath.Trim();
        if (Path.IsPathRooted(rel)) { error = "Paths must be relative to the workspace root."; return null; }
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(fullRoot, rel));
        if (!full.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        { error = $"The path is outside the workspace: {relativePath}"; return null; }
        var segments = Path.GetRelativePath(fullRoot, full).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (segments.Any(s => s.StartsWith('.') && s != "."))
        { error = "Hidden files and folders (for example .terraform) are not available."; return null; }
        return full;
    }

    private static bool IsStateFile(string name) =>
        name.StartsWith("terraform.tfstate", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tfstate", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlanFile(string name) =>
        name.Equals("tfplan", StringComparison.OrdinalIgnoreCase) || name.StartsWith("tfplan-", StringComparison.OrdinalIgnoreCase);

    /// <summary>What the model sees of a file: secrets in configuration and variable files are masked.</summary>
    internal static string RedactForModel(string fileName, string content)
    {
        if (fileName.EndsWith(".tfvars", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".tfvars.json", StringComparison.OrdinalIgnoreCase))
            return AiContextRedactor.RedactTfvars(content, fileName);
        if (fileName.EndsWith(".tf", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".hcl", StringComparison.OrdinalIgnoreCase))
            return AiContextRedactor.RedactConfig(content, int.MaxValue);
        if (fileName.EndsWith(".tf.json", StringComparison.OrdinalIgnoreCase))
            return AiContextRedactor.RedactTfvars(content, fileName);
        return AiContextRedactor.Scrub(content);
    }

    /// <summary>Reads a workspace file as text, or explains why it cannot be read.</summary>
    private static (string? Text, string? Error) ReadTextFile(string full)
    {
        var info = new FileInfo(full);
        if (!info.Exists) return (null, "The file does not exist.");
        if (IsStateFile(info.Name)) return (null, "Terraform state files cannot be read directly; use get_terraform_state, which redacts secrets.");
        if (IsPlanFile(info.Name)) return (null, "Saved plan files are binary; use terraform_plan to see the changes.");
        if (info.Length > MaxReadableBytes) return (null, $"The file is too large to read ({info.Length / 1024} KB).");
        var bytes = File.ReadAllBytes(full);
        if (bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).IndexOf((byte)0) >= 0) return (null, "The file is binary.");
        return (Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'), null);
    }

    private AgentToolResult ListFiles(AgentToolContext ctx, ToolArgs args)
    {
        var dir = ResolveReadablePath(ctx.SourceDir, args.Str("path"), out var error);
        if (dir is null) return AgentToolResult.Error(error!);
        if (!Directory.Exists(dir)) return AgentToolResult.Error("The folder does not exist.");

        var sb = new StringBuilder();
        var count = 0;
        foreach (var file in EnumerateWorkspaceFiles(dir))
        {
            if (++count > MaxListedFiles) { sb.AppendLine($"... more files not listed (limit {MaxListedFiles})"); break; }
            var rel = Path.GetRelativePath(ctx.SourceDir, file).Replace('\\', '/');
            var name = Path.GetFileName(file);
            var note = IsStateFile(name) ? " (Terraform state: use get_terraform_state)" : IsPlanFile(name) ? " (saved plan)" : "";
            sb.AppendLine($"{rel}  {FormatSize(new FileInfo(file).Length)}{note}");
        }
        return AgentToolResult.Ok(count == 0 ? "The folder has no files." : sb.ToString().TrimEnd());
    }

    private static string FormatSize(long bytes) => bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:0.#} KB";

    private AgentToolResult ReadFile(AgentToolContext ctx, ToolArgs args)
    {
        var full = ResolveReadablePath(ctx.SourceDir, args.Str("path"), out var error);
        if (full is null) return AgentToolResult.Error(error!);
        if (Directory.Exists(full)) return AgentToolResult.Error("That is a folder; use list_files.");
        var (text, readError) = ReadTextFile(full);
        if (text is null) return AgentToolResult.Error(readError!);

        var lines = RedactForModel(Path.GetFileName(full), text).Replace("\r\n", "\n").Split('\n');
        var start = Math.Max(1, args.Int("start_line") ?? 1);
        var max = Math.Clamp(args.Int("max_lines") ?? DefaultReadLines, 1, 2000);
        if (start > lines.Length) return AgentToolResult.Error($"The file has only {lines.Length} lines.");
        var end = Math.Min(lines.Length, start + max - 1);
        var rel = Path.GetRelativePath(ctx.SourceDir, full).Replace('\\', '/');
        var header = start == 1 && end == lines.Length
            ? $"{rel} ({lines.Length} lines)"
            : $"{rel} (lines {start}-{end} of {lines.Length}; use start_line to read more)";
        return AgentToolResult.Ok(header + "\n" + string.Join('\n', lines[(start - 1)..end]));
    }

    private AgentToolResult SearchFiles(AgentToolContext ctx, ToolArgs args)
    {
        var query = args.Str("query");
        if (string.IsNullOrEmpty(query)) return AgentToolResult.Error("query is required.");
        Regex matcher;
        try
        {
            matcher = new Regex(args.Bool("regex") ? query : Regex.Escape(query),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException ex)
        {
            return AgentToolResult.Error("Invalid regular expression: " + ex.Message);
        }
        var extension = args.Str("file_extension");

        var sb = new StringBuilder();
        var matches = 0;
        try
        {
            foreach (var file in EnumerateWorkspaceFiles(ctx.SourceDir))
            {
                var name = Path.GetFileName(file);
                if (extension is not null && !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
                if (IsStateFile(name) || IsPlanFile(name)) continue;
                var (text, _) = ReadTextFile(file);
                if (text is null) continue;
                var rel = Path.GetRelativePath(ctx.SourceDir, file).Replace('\\', '/');
                var lines = RedactForModel(name, text).Replace("\r\n", "\n").Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!matcher.IsMatch(lines[i])) continue;
                    var line = lines[i].Trim();
                    sb.AppendLine($"{rel}:{i + 1}: {(line.Length > 240 ? line[..240] + "..." : line)}");
                    if (++matches >= MaxSearchMatches)
                    {
                        sb.AppendLine($"... stopped after {MaxSearchMatches} matches; narrow the query.");
                        return AgentToolResult.Ok(sb.ToString().TrimEnd());
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return AgentToolResult.Error("The regular expression took too long; simplify it.");
        }
        return AgentToolResult.Ok(matches == 0 ? $"No matches for '{query}'." : sb.ToString().TrimEnd());
    }

    // ------------------------------------------------------------------------------------------
    // Changing files
    // ------------------------------------------------------------------------------------------

    private static readonly Regex RedactionMarker = new(@"\[redacted\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Computes a file change without writing it (used for approval previews and for the change itself).</summary>
    internal static PreparedChange PrepareFileChange(AgentToolContext ctx, string tool, ToolArgs args)
    {
        var relInput = args.Str("path") ?? "";
        var full = AiService.ResolveEditablePath(ctx.SourceDir, relInput, out var pathError);
        if (full is null) return PreparedChange.Fail(relInput, pathError ?? "Invalid path");
        var rel = Path.GetRelativePath(ctx.SourceDir, full).Replace('\\', '/');
        if (Directory.Exists(full)) return PreparedChange.Fail(rel, "That path is a folder.");

        string? before = null;
        if (File.Exists(full))
        {
            var (text, error) = ReadTextFile(full);
            if (text is null) return PreparedChange.Fail(rel, error!);
            before = text;
        }

        string? after;
        string kind;
        switch (tool)
        {
            case "write_file":
            {
                var content = args.Str("content");
                if (content is null) return PreparedChange.Fail(rel, "content is required.");
                after = MatchLineEndings(content, before);
                kind = before is null ? "create" : "edit";
                break;
            }
            case "edit_file":
            {
                if (before is null) return PreparedChange.Fail(rel, $"{rel} does not exist. Use write_file to create it.");
                var oldText = args.Str("old_text");
                var newText = args.Str("new_text");
                if (string.IsNullOrEmpty(oldText)) return PreparedChange.Fail(rel, "old_text is required and cannot be empty.");
                if (newText is null) return PreparedChange.Fail(rel, "new_text is required (use an empty string to delete text).");

                var crlf = before.Contains("\r\n");
                var work = crlf ? before.Replace("\r\n", "\n") : before;
                oldText = oldText.Replace("\r\n", "\n");
                newText = newText.Replace("\r\n", "\n");
                var count = CountOccurrences(work, oldText);
                if (count == 0)
                {
                    var hint = RedactionMarker.IsMatch(oldText) || RedactionMarker.IsMatch(RedactForModel(Path.GetFileName(full), before))
                        ? " Some values in this file are hidden from you as [REDACTED]; choose old_text that does not include them."
                        : " Read the file again and copy the exact text, including indentation.";
                    return PreparedChange.Fail(rel, $"old_text was not found in {rel}.{hint}");
                }
                if (count > 1 && !args.Bool("replace_all"))
                    return PreparedChange.Fail(rel, $"old_text occurs {count} times in {rel}. Include more surrounding lines so it is unique, or set replace_all.");
                var result = args.Bool("replace_all")
                    ? work.Replace(oldText, newText, StringComparison.Ordinal)
                    : ReplaceFirst(work, oldText, newText);
                after = crlf ? result.Replace("\n", "\r\n") : result;
                kind = "edit";
                break;
            }
            case "delete_file":
                if (before is null) return PreparedChange.Fail(rel, $"{rel} does not exist.");
                after = null;
                kind = "delete";
                break;
            default:
                return PreparedChange.Fail(rel, $"{tool} does not change files.");
        }

        if (after is not null)
        {
            // Never introduce constructs that run programs on the server during plan or apply.
            var dangerousBefore = before is null ? 0 : AiService.DangerousConstruct.Matches(before).Count;
            if (AiService.DangerousConstruct.Matches(after).Count > dangerousBefore)
                return PreparedChange.Fail(rel, "Refused: the change adds a local-exec/remote-exec provisioner or an external data source or provider, which would run programs on the platform server.");
            // Copying a redaction placeholder back into the file would destroy the real value.
            var markersBefore = before is null ? 0 : RedactionMarker.Matches(before).Count;
            if (RedactionMarker.Matches(after).Count > markersBefore)
                return PreparedChange.Fail(rel, "Refused: the new content contains a [REDACTED] placeholder. Redacted values are hidden from you; edit only the lines you need with edit_file and leave hidden values untouched.");
        }
        return new PreparedChange(full, rel, before, after, kind, null);
    }

    private AgentToolResult ApplyFileChange(AgentToolContext ctx, string tool, ToolArgs args)
    {
        var change = PrepareFileChange(ctx, tool, args);
        if (change.Error is not null) return AgentToolResult.Error(change.Error);
        if (change.Before == change.After) return AgentToolResult.Ok($"{change.RelativePath} already has that content; nothing changed.");

        var record = RecordAndWrite(ctx, change.FullPath!, change.RelativePath, change.Before, change.After, change.Kind);
        var verb = change.Kind switch { "create" => "Created", "delete" => "Deleted", _ => "Edited" };
        var stats = CountDiffLines(record.Diff);
        return AgentToolResult.Ok($"{verb} {change.RelativePath} (+{stats.Added} -{stats.Removed} lines). Run terraform_validate to check the configuration.", record);
    }

    /// <summary>Backs up the current content, writes the new content and returns the change record.</summary>
    private AgentFileChange RecordAndWrite(AgentToolContext ctx, string full, string rel, string? before, string? after, string kind)
    {
        var record = new AgentFileChange { Path = rel, Kind = kind };
        if (before is not null)
        {
            var backup = Path.Combine(_store.BackupDirectory(ctx.Session.Id), record.Id + ".bak");
            File.WriteAllText(backup, before);
            record.BackupFile = backup;
        }
        if (after is null)
        {
            File.Delete(full);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, after);
        }
        record.ContentHashAfter = after is null ? "" : Hash(after);
        record.Diff = ScrubText(ctx, AgentDiff.Unified(before, after, rel).Diff);
        _logger.LogInformation("Agent {Kind} {Path} in workspace {WorkspaceId} (session {SessionId})", kind, rel, ctx.Workspace.Id, ctx.Session.Id);
        return record;
    }

    /// <summary>Restores the file to its content before <paramref name="change"/>.</summary>
    public (bool Ok, string Message) RevertChange(AgentToolContext ctx, AgentFileChange change, bool force)
    {
        if (change.Reverted) return (false, "This change was already reverted.");
        var full = AiService.ResolveEditablePath(ctx.SourceDir, change.Path, out var pathError);
        if (full is null) return (false, pathError ?? "Invalid path");

        var later = ctx.Session.Changes.FirstOrDefault(c => !c.Reverted && c.Path == change.Path && c.Timestamp > change.Timestamp && c.Id != change.Id);
        if (later is not null) return (false, $"A later change to {change.Path} must be reverted first.");

        var current = File.Exists(full) ? File.ReadAllText(full) : null;
        var currentHash = current is null ? "" : Hash(current);
        if (!force && currentHash != change.ContentHashAfter)
            return (false, $"{change.Path} was modified after the agent changed it. Revert with force to overwrite those modifications.");

        string? original = null;
        if (change.BackupFile is not null)
        {
            if (!File.Exists(change.BackupFile)) return (false, "The backup of this change is missing.");
            original = File.ReadAllText(change.BackupFile);
        }
        if (original is null)
        {
            if (File.Exists(full)) File.Delete(full);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, original);
        }
        change.Reverted = true;
        return (true, original is null ? $"Removed {change.Path}, which the agent had created." : $"Restored {change.Path}.");
    }

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static AgentDiff.Stats CountDiffLines(string diff)
    {
        int added = 0, removed = 0;
        foreach (var line in diff.Split('\n'))
        {
            if (line.StartsWith("+++") || line.StartsWith("---")) continue;
            if (line.StartsWith('+')) added++;
            else if (line.StartsWith('-')) removed++;
        }
        return new AgentDiff.Stats(added, removed);
    }

    private static string MatchLineEndings(string content, string? existing)
    {
        var normalized = content.Replace("\r\n", "\n");
        return existing is not null && existing.Contains("\r\n") ? normalized.Replace("\n", "\r\n") : normalized;
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue)
    {
        var index = text.IndexOf(oldValue, StringComparison.Ordinal);
        return text[..index] + newValue + text[(index + oldValue.Length)..];
    }
}
