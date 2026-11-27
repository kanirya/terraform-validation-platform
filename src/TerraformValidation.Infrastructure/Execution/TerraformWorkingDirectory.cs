using System.Text;
using System.Text.RegularExpressions;
using TerraformValidation.Application.Configuration;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>
/// Manages the private working copy in which Terraform runs, so the user's own files are never
/// modified by the platform.
/// <list type="bullet">
/// <item>Workspace runs use one directory per workspace (so <c>.terraform</c> and providers are reused);
/// LocalStack runs use a separate directory so emulator state never mixes with real AWS state.</item>
/// <item>Runs without a workspace get a directory per run.</item>
/// <item>Each sync mirrors the source: new and changed files are copied, files deleted from the source
/// are deleted from the copy, and <c>.terraform.lock.hcl</c> is copied so provider versions stay locked.</item>
/// <item>Saved plans are stored per run (<c>tfplan-{runId}</c>) so applying a run applies that run's plan.</item>
/// </list>
/// </summary>
public static partial class TerraformWorkingDirectory
{
    public const string WorkspacesFolder = "tf-platform-workspaces";
    public const string RunsFolder = "tf-platform-runs";
    public const string LocalStackSuffix = "-localstack";
    public const string LocalStackOverrideFile = "_platform_localstack_override.tf";
    public const string LocalStackProviderFile = "_platform_localstack_provider.tf";
    private const string LockFile = ".terraform.lock.hcl";
    private static readonly TimeSpan StalePlanAge = TimeSpan.FromDays(7);

    /// <summary>Root folder for working copies (configurable so container deployments can use a shared host path).</summary>
    public static string Root(ExecutionConfig? config) =>
        string.IsNullOrWhiteSpace(config?.WorkingDirectoryRoot) ? Path.GetTempPath() : config!.WorkingDirectoryRoot!;

    public static string PathFor(string root, Guid? workspaceId, Guid runId, bool localStack) =>
        workspaceId is { } ws
            ? Path.Combine(root, WorkspacesFolder, ws + (localStack ? LocalStackSuffix : string.Empty))
            : Path.Combine(root, RunsFolder, runId.ToString());

    public static string PlanFileName(Guid runId) => $"tfplan-{runId:N}";

    /// <summary>
    /// Mirrors <paramref name="sourceDir"/> into <paramref name="workingDir"/> and prepares it for the
    /// given mode. Returns log lines describing what was changed in the copy.
    /// </summary>
    public static List<string> Prepare(string sourceDir, string workingDir, bool localStack, LocalStackConfig? localStackConfig)
    {
        var log = new List<string>();
        Directory.CreateDirectory(workingDir);
        MirrorDirectory(sourceDir, workingDir, isRoot: true, copyState: !localStack);
        RemoveStalePlans(workingDir);

        foreach (var tf in Directory.GetFiles(workingDir, "*.tf"))
        {
            var content = File.ReadAllText(tf);
            var stripped = RemoveCloudBlock(content);
            if (!ReferenceEquals(stripped, content) && stripped != content)
            {
                File.WriteAllText(tf, stripped);
                log.Add($"Removed the cloud {{}} block from the working copy of {Path.GetFileName(tf)}");
            }
        }

        if (localStack && localStackConfig is not null && UsesAwsProvider(workingDir))
        {
            var hasDefaultAwsProvider = HasUnaliasedAwsProvider(workingDir);
            var fileName = hasDefaultAwsProvider ? LocalStackOverrideFile : LocalStackProviderFile;
            File.WriteAllText(Path.Combine(workingDir, fileName), BuildLocalStackProvider(localStackConfig));
            log.Add(hasDefaultAwsProvider
                ? $"Wrote {fileName}: the aws provider is redirected to LocalStack"
                : $"Wrote {fileName}: added an aws provider pointing at LocalStack");
        }

        return log;
    }

    /// <summary>Copies state written by an apply back to the user's directory (real AWS only).</summary>
    public static void SyncStateBack(string workingDir, string sourceDir)
    {
        if (string.Equals(Path.GetFullPath(workingDir), Path.GetFullPath(sourceDir), StringComparison.OrdinalIgnoreCase))
            return;
        foreach (var name in new[] { "terraform.tfstate", "terraform.tfstate.backup" })
        {
            var from = Path.Combine(workingDir, name);
            if (File.Exists(from))
                File.Copy(from, Path.Combine(sourceDir, name), overwrite: true);
        }
    }

    // ------------------------------------------------------------------------------------------

    private static bool IsPlatformFile(string name) =>
        name.StartsWith("_platform_", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlanFile(string name) =>
        name.Equals("tfplan", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("tfplan-", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("tfrefresh", StringComparison.OrdinalIgnoreCase);

    private static bool IsStateFile(string name) =>
        name.StartsWith("terraform.tfstate", StringComparison.OrdinalIgnoreCase);

    private static void MirrorDirectory(string source, string target, bool isRoot, bool copyState)
    {
        Directory.CreateDirectory(target);
        var sourceFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.GetFiles(source))
        {
            var name = Path.GetFileName(file);
            if (isRoot && (IsPlanFile(name) || IsPlatformFile(name))) continue;
            if (name.StartsWith('.') && !(isRoot && name.Equals(LockFile, StringComparison.OrdinalIgnoreCase))) continue;
            if (isRoot && IsStateFile(name) && !copyState) continue;
            sourceFiles.Add(name);
            var dest = Path.Combine(target, name);
            if (!File.Exists(dest) || File.GetLastWriteTimeUtc(dest) != File.GetLastWriteTimeUtc(file) ||
                new FileInfo(dest).Length != new FileInfo(file).Length)
            {
                File.Copy(file, dest, overwrite: true);
                File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(file));
            }
        }

        // Remove files that no longer exist in the source, keeping Terraform's own working files.
        foreach (var file in Directory.GetFiles(target))
        {
            var name = Path.GetFileName(file);
            if (sourceFiles.Contains(name)) continue;
            if (isRoot && (IsPlanFile(name) || IsStateFile(name) || name.StartsWith('.'))) continue;
            try { File.Delete(file); } catch { /* best effort */ }
        }

        var sourceDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.') || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
            sourceDirs.Add(name);
            MirrorDirectory(dir, Path.Combine(target, name), isRoot: false, copyState: copyState);
        }
        foreach (var dir in Directory.GetDirectories(target))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.') || sourceDirs.Contains(name)) continue;
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    private static void RemoveStalePlans(string workingDir)
    {
        foreach (var file in Directory.GetFiles(workingDir, "tfplan*"))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > StalePlanAge)
                    File.Delete(file);
            }
            catch { /* best effort */ }
        }
    }

    [GeneratedRegex(@"(?m)^[ \t]*cloud[ \t]*\{")]
    private static partial Regex CloudBlockStart();

    [GeneratedRegex(@"(?m)^[ \t]*provider[ \t]+""aws""[ \t]*\{")]
    private static partial Regex AwsProviderStart();

    [GeneratedRegex(@"(?m)^[ \t]*alias[ \t]*=")]
    private static partial Regex AliasAttribute();

    /// <summary>
    /// Removes a <c>cloud { ... }</c> block (HCP Terraform) from configuration text. Only a block that
    /// starts a line is matched, and braces inside strings and comments are ignored, so other text
    /// containing the word "cloud" is left alone. Returns the input unchanged when there is no block.
    /// </summary>
    public static string RemoveCloudBlock(string content)
    {
        var match = CloudBlockStart().Match(content);
        if (!match.Success) return content;

        var openBrace = content.IndexOf('{', match.Index);
        var end = FindBlockEnd(content, openBrace);
        if (end < 0) return content; // unbalanced: leave it for terraform to report

        var lineStart = content.LastIndexOf('\n', Math.Max(0, match.Index - 1)) + 1;
        if (match.Index == 0) lineStart = 0;
        var removeTo = end + 1;
        if (removeTo < content.Length && content[removeTo] == '\r') removeTo++;
        if (removeTo < content.Length && content[removeTo] == '\n') removeTo++;
        return content[..lineStart] + content[removeTo..];
    }

    [GeneratedRegex(@"(?m)^[ \t]*(resource|data)[ \t]+""aws_|hashicorp/aws|^[ \t]*provider[ \t]+""aws""")]
    private static partial Regex AwsUsage();

    /// <summary>True when the configuration uses the AWS provider at all (otherwise nothing is redirected).</summary>
    public static bool UsesAwsProvider(string dir) =>
        Directory.GetFiles(dir, "*.tf", SearchOption.AllDirectories)
            .Where(f => !IsPlatformFile(Path.GetFileName(f)) && !f.Contains(Path.DirectorySeparatorChar + ".terraform" + Path.DirectorySeparatorChar))
            .Any(f => AwsUsage().IsMatch(File.ReadAllText(f)));

    /// <summary>True when any .tf file in the directory declares a default (unaliased) aws provider.</summary>
    public static bool HasUnaliasedAwsProvider(string dir)
    {
        foreach (var tf in Directory.GetFiles(dir, "*.tf"))
        {
            if (IsPlatformFile(Path.GetFileName(tf))) continue;
            var content = File.ReadAllText(tf);
            foreach (Match m in AwsProviderStart().Matches(content))
            {
                var open = content.IndexOf('{', m.Index);
                var end = FindBlockEnd(content, open);
                if (end < 0) continue;
                var body = content.Substring(open + 1, end - open - 1);
                if (!AliasAttribute().IsMatch(body)) return true;
            }
        }
        return false;
    }

    /// <summary>Returns the index of the brace closing the block opened at <paramref name="openBrace"/>, or -1.</summary>
    private static int FindBlockEnd(string s, int openBrace)
    {
        if (openBrace < 0) return -1;
        var depth = 0;
        for (var i = openBrace; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '"')
            {
                for (i++; i < s.Length && s[i] != '"'; i++)
                    if (s[i] == '\\') i++;
                continue;
            }
            if (c == '#' || (c == '/' && i + 1 < s.Length && s[i + 1] == '/'))
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                var close = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (close < 0) return -1;
                i = close + 1;
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }
        return -1;
    }

    private static readonly string[] LocalStackServices =
    {
        "cloudwatch", "dynamodb", "ec2", "iam", "kms", "lambda", "s3", "secretsmanager", "sns", "sqs", "ssm", "sts",
    };

    public static string BuildLocalStackProvider(LocalStackConfig config)
    {
        var endpoint = config.Endpoint.TrimEnd('/');
        var sb = new StringBuilder();
        sb.AppendLine("# Generated by the Terraform Validation Platform for a local-apply run. Do not edit.");
        sb.AppendLine("provider \"aws\" {");
        sb.AppendLine("  access_key                  = \"test\"");
        sb.AppendLine("  secret_key                  = \"test\"");
        sb.AppendLine($"  region                      = \"{config.Region}\"");
        sb.AppendLine("  s3_use_path_style           = true");
        sb.AppendLine("  skip_credentials_validation = true");
        sb.AppendLine("  skip_metadata_api_check     = true");
        sb.AppendLine("  skip_requesting_account_id  = true");
        sb.AppendLine("  endpoints {");
        foreach (var service in LocalStackServices)
            sb.AppendLine($"    {service.PadRight(14)} = \"{endpoint}\"");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
