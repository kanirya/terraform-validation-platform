using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Extracts module metadata from an uploaded Terraform module archive (tar.gz):
/// input variables, outputs, required providers, resource types, and a README.
/// Also validates the archive contains a valid root module (at least one .tf file).
/// Requirements: 13.2 (valid root module), 13.6 (metadata extraction), 14.3 (README).
/// </summary>
public class ModuleMetadataExtractor : IModuleMetadataExtractor
{
    public async Task<ModuleMetadataResult> ExtractAsync(Stream archive, CancellationToken ct = default)
    {
        var variables = new List<ModuleVariableInfo>();
        var outputs = new List<ModuleOutputInfo>();
        var providers = new List<string>();
        var resources = new List<string>();
        string? readme = null;
        var readmeDepth = int.MaxValue;
        bool hasRootTfFile = false;

        using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
        using var tar = new TarReader(gzip);

        while (await tar.GetNextEntryAsync(true, ct) is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                continue;

            var relativePath = NormalizePath(entry.Name);
            if (relativePath.Length == 0)
                continue;

            var fileName = GetFileName(relativePath);
            var depth = relativePath.Count(c => c == '/');

            if (fileName.EndsWith(".tf", StringComparison.OrdinalIgnoreCase))
            {
                // A root module is one whose .tf files live at the archive root (depth 0).
                if (depth == 0)
                    hasRootTfFile = true;

                var content = await ReadEntryAsync(entry, ct);
                ExtractFromHcl(content, variables, outputs, providers, resources);
            }
            else if (fileName.Equals("README.md", StringComparison.OrdinalIgnoreCase) ||
                     fileName.Equals("README", StringComparison.OrdinalIgnoreCase) ||
                     fileName.Equals("README.markdown", StringComparison.OrdinalIgnoreCase))
            {
                // Prefer the README closest to the archive root.
                if (depth < readmeDepth)
                {
                    readme = await ReadEntryAsync(entry, ct);
                    readmeDepth = depth;
                }
            }
        }

        if (!hasRootTfFile)
            throw new InvalidOperationException(
                "Archive does not contain a valid root module. At least one .tf file (e.g. main.tf) is required at the archive root.");

        return new ModuleMetadataResult(
            DistinctByName(variables),
            DistinctOutputs(outputs),
            providers.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
            resources.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList(),
            readme);
    }

    private static async Task<string> ReadEntryAsync(TarEntry entry, CancellationToken ct)
    {
        if (entry.DataStream is null)
            return string.Empty;
        using var sr = new StreamReader(entry.DataStream, leaveOpen: true);
        return await sr.ReadToEndAsync(ct);
    }

    private static string NormalizePath(string name)
    {
        var normalized = name.Replace('\\', '/').Trim();
        // Strip any leading "./" or "/" segments.
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized.TrimStart('/');
    }

    private static string GetFileName(string path)
    {
        var idx = path.LastIndexOf('/');
        return idx >= 0 ? path[(idx + 1)..] : path;
    }

    private static void ExtractFromHcl(
        string content,
        List<ModuleVariableInfo> vars,
        List<ModuleOutputInfo> outputs,
        List<string> providers,
        List<string> resources)
    {
        if (string.IsNullOrWhiteSpace(content))
            return;

        var stripped = StripComments(content);

        // variable "name" { ... }
        foreach (var block in FindBlocks(stripped, "variable"))
        {
            var type = ExtractAttribute(block.Body, "type") ?? "string";
            var description = ExtractStringAttribute(block.Body, "description");
            var @default = ExtractAttribute(block.Body, "default");
            vars.Add(new ModuleVariableInfo(block.Label, NormalizeType(type), description, @default));
        }

        // output "name" { ... }
        foreach (var block in FindBlocks(stripped, "output"))
        {
            var description = ExtractStringAttribute(block.Body, "description");
            outputs.Add(new ModuleOutputInfo(block.Label, description));
        }

        // resource "type" "name" { ... }
        foreach (Match m in Regex.Matches(stripped, "resource\\s+\"([^\"]+)\"\\s+\"[^\"]+\""))
            resources.Add(m.Groups[1].Value);

        // required_providers { aws = { ... } google = { ... } }
        foreach (var block in FindBlocks(stripped, "required_providers"))
        {
            foreach (Match m in Regex.Matches(block.Body, "(?m)^\\s*([A-Za-z_][A-Za-z0-9_-]*)\\s*="))
                providers.Add(m.Groups[1].Value);
        }

        // provider "aws" { ... } as a fallback signal.
        foreach (Match m in Regex.Matches(stripped, "provider\\s+\"([^\"]+)\""))
            providers.Add(m.Groups[1].Value);
    }

    /// <summary>Finds all blocks of the form <c>keyword ["label"]? { ... }</c> with balanced braces.</summary>
    private static IEnumerable<(string Label, string Body)> FindBlocks(string content, string keyword)
    {
        // Handles labelled blocks (variable/output) and label-less blocks (required_providers).
        var pattern = "\\b" + keyword + "\\s+(?:\"([^\"]*)\")?\\s*\\{";
        foreach (Match m in Regex.Matches(content, pattern))
        {
            var label = m.Groups[1].Success ? m.Groups[1].Value : string.Empty;
            var openBrace = m.Index + m.Length - 1;
            var body = ExtractBalancedBody(content, openBrace);
            if (body is not null)
                yield return (label, body);
        }
    }

    /// <summary>Given the index of an opening brace, returns the content between it and its matching close brace.</summary>
    private static string? ExtractBalancedBody(string content, int openBraceIndex)
    {
        var depth = 0;
        for (var i = openBraceIndex; i < content.Length; i++)
        {
            var c = content[i];
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return content.Substring(openBraceIndex + 1, i - openBraceIndex - 1);
            }
        }
        return null;
    }

    private static string? ExtractAttribute(string body, string name)
    {
        var m = Regex.Match(body, "(?m)^\\s*" + Regex.Escape(name) + "\\s*=\\s*(.+?)\\s*$");
        if (!m.Success)
            return null;
        return m.Groups[1].Value.Trim();
    }

    private static string? ExtractStringAttribute(string body, string name)
    {
        var m = Regex.Match(body, "(?m)^\\s*" + Regex.Escape(name) + "\\s*=\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string NormalizeType(string type)
    {
        // Strip HCL type wrapper expressions to a readable form, e.g. `${string}` or quotes.
        var trimmed = type.Trim();
        if (trimmed.StartsWith('"') && trimmed.EndsWith('"') && trimmed.Length >= 2)
            trimmed = trimmed[1..^1];
        return string.IsNullOrWhiteSpace(trimmed) ? "string" : trimmed;
    }

    private static string StripComments(string content)
    {
        // Remove /* */ block comments and # / // line comments while preserving structure.
        var noBlock = Regex.Replace(content, "/\\*.*?\\*/", string.Empty, RegexOptions.Singleline);
        var noLine = Regex.Replace(noBlock, "(?m)(#|//).*$", string.Empty);
        return noLine;
    }

    private static List<ModuleVariableInfo> DistinctByName(List<ModuleVariableInfo> vars)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ModuleVariableInfo>();
        foreach (var v in vars)
            if (seen.Add(v.Name))
                result.Add(v);
        return result;
    }

    private static List<ModuleOutputInfo> DistinctOutputs(List<ModuleOutputInfo> outputs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ModuleOutputInfo>();
        foreach (var o in outputs)
            if (seen.Add(o.Name))
                result.Add(o);
        return result;
    }
}
