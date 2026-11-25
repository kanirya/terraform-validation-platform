using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Resolves private <see cref="ModuleRegistryService.RegistryHost"/> module references in a
/// workspace's Terraform configuration during plan execution (Requirement 14.5).
/// <para>
/// It parses <c>module</c> blocks, detects sources of the form
/// <c>app.example.com/{namespace}/{name}/{provider}</c>, resolves the requested version
/// (or the latest published version when none is pinned), downloads the archive from the
/// registry via <see cref="IModuleRegistryService.DownloadVersionAsync"/> — which increments
/// the version download count (Requirement 14.7) — extracts it under <c>.terraform/modules</c>,
/// and rewrites the source reference to the local path so Terraform can consume it without a
/// live registry protocol.
/// </para>
/// </summary>
public class ModuleResolutionService : IModuleResolutionService
{
    private readonly IModuleRegistryService _registry;
    private readonly IModuleRegistryRepository _modules;
    private readonly IModuleVersionRepository _versions;
    private readonly ILogger<ModuleResolutionService> _logger;

    private static readonly Regex ModuleHeaderRegex = new(
        @"module\s+""(?<label>[^""]+)""\s*\{",
        RegexOptions.Compiled);

    private static readonly Regex SourceAttrRegex = new(
        @"source\s*=\s*""(?<source>[^""]+)""",
        RegexOptions.Compiled);

    private static readonly Regex VersionAttrRegex = new(
        @"version\s*=\s*""(?<version>[^""]+)""",
        RegexOptions.Compiled);

    public ModuleResolutionService(
        IModuleRegistryService registry,
        IModuleRegistryRepository modules,
        IModuleVersionRepository versions,
        ILogger<ModuleResolutionService> logger)
    {
        _registry = registry;
        _modules = modules;
        _versions = versions;
        _logger = logger;
    }

    public async Task<ModuleResolutionResult> ResolveModulesAsync(Guid? organizationId, string sourceDirectory, CancellationToken ct = default)
    {
        // Module lookups are org-scoped; without an organization there is nothing to resolve.
        if (organizationId is null || organizationId == Guid.Empty)
        {
            _logger.LogDebug("Module resolution skipped: no organization scope provided");
            return ModuleResolutionResult.Empty;
        }

        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            _logger.LogDebug("Module resolution skipped: source directory '{SourceDir}' does not exist", sourceDirectory);
            return ModuleResolutionResult.Empty;
        }

        var resolved = new List<ResolvedModuleReference>();

        // Root-module .tf files are where private registry modules are referenced. Only the top
        // level is scanned so downloaded modules (under .terraform) and example directories are
        // not re-processed.
        var tfFiles = Directory.EnumerateFiles(sourceDirectory, "*.tf", SearchOption.TopDirectoryOnly).ToList();

        // Track how many distinct private sources we have resolved so rewrites stay idempotent.
        var alreadyResolved = new Dictionary<(string Source, string? Version), ResolvedModuleReference>();

        foreach (var file in tfFiles)
        {
            string content;
            try
            {
                content = await File.ReadAllTextAsync(file, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read Terraform file '{File}' during module resolution", file);
                continue;
            }

            var references = ParseModuleReferences(content)
                .Where(r => IsPrivateRegistrySource(r.Source))
                .ToList();

            if (references.Count == 0) continue;

            var updatedContent = content;

            foreach (var reference in references)
            {
                ct.ThrowIfCancellationRequested();

                if (!TryParseSource(reference.Source, out var ns, out var name, out var provider))
                {
                    _logger.LogWarning("Private module source '{Source}' is malformed; skipping", reference.Source);
                    continue;
                }

                try
                {
                    ResolvedModuleReference? resolvedRef;
                    if (!alreadyResolved.TryGetValue((reference.Source, reference.Version), out resolvedRef))
                    {
                        var module = await _modules.GetByNameAsync(organizationId.Value, ns, name, provider, ct);
                        if (module is null)
                        {
                            _logger.LogWarning("Private module '{Source}' not found in registry for organization {OrgId}",
                                reference.Source, organizationId);
                            continue;
                        }

                        var version = reference.Version;
                        if (string.IsNullOrWhiteSpace(version))
                        {
                            version = await ResolveLatestVersionAsync(module.Id, ct);
                            if (version is null)
                            {
                                _logger.LogWarning("Private module '{Source}' has no published versions", reference.Source);
                                continue;
                            }
                        }

                        // Downloads the archive and increments the download count (Requirements 14.5, 14.7).
                        await using var archive = await _registry.DownloadVersionAsync(module.Id, version, ct);

                        var localPath = Path.Combine(sourceDirectory, ".terraform", "modules", reference.Label);
                        await ExtractArchiveAsync(archive, localPath, ct);

                        resolvedRef = new ResolvedModuleReference(ns, name, provider, version, localPath);
                        alreadyResolved[(reference.Source, reference.Version)] = resolvedRef;
                        resolved.Add(resolvedRef);

                        _logger.LogInformation("Resolved private module {Source}@{Version} into {LocalPath}",
                            reference.Source, version, localPath);
                    }

                    // Rewrite the source reference to the local extracted path so Terraform can
                    // consume it without a live registry protocol.
                    updatedContent = RewriteSource(updatedContent, reference.Source, resolvedRef.LocalPath);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to resolve private module {Source}", reference.Source);
                }
            }

            if (!ReferenceEquals(updatedContent, content) && updatedContent != content)
            {
                try
                {
                    await File.WriteAllTextAsync(file, updatedContent, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to rewrite module sources in '{File}'", file);
                }
            }
        }

        return new ModuleResolutionResult(resolved);
    }

    /// <summary>
    /// Parses <c>module</c> blocks from a Terraform configuration string and returns each
    /// block's label, source, and (optional) version. Pure/deterministic to enable direct
    /// unit testing without touching the file system.
    /// </summary>
    public static IReadOnlyList<ParsedModuleReference> ParseModuleReferences(string content)
    {
        var results = new List<ParsedModuleReference>();
        if (string.IsNullOrEmpty(content)) return results;

        foreach (var block in ExtractModuleBlocks(content))
        {
            var sourceMatch = SourceAttrRegex.Match(block.Body);
            if (!sourceMatch.Success) continue;

            var versionMatch = VersionAttrRegex.Match(block.Body);
            var version = versionMatch.Success ? versionMatch.Groups["version"].Value : null;

            results.Add(new ParsedModuleReference(block.Label, sourceMatch.Groups["source"].Value, version));
        }

        return results;
    }

    /// <summary>Returns true when a module source targets the private registry host.</summary>
    public static bool IsPrivateRegistrySource(string source) =>
        TryParseSource(source, out _, out _, out _);

    /// <summary>
    /// Parses <c>app.example.com/{namespace}/{name}/{provider}</c> into its components.
    /// </summary>
    public static bool TryParseSource(string source, out string @namespace, out string name, out string provider)
    {
        @namespace = name = provider = string.Empty;
        if (string.IsNullOrWhiteSpace(source)) return false;

        var prefix = ModuleRegistryService.RegistryHost + "/";
        if (!source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var remainder = source[prefix.Length..];
        var parts = remainder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3) return false;

        @namespace = parts[0];
        name = parts[1];
        provider = parts[2];
        return true;
    }

    private static string RewriteSource(string content, string oldSource, string localPath)
    {
        // Escape backslashes so the rewritten HCL string literal remains valid on Windows paths.
        var escaped = localPath.Replace("\\", "\\\\");
        return content.Replace($"\"{oldSource}\"", $"\"{escaped}\"");
    }

    private async Task<string?> ResolveLatestVersionAsync(Guid moduleId, CancellationToken ct)
    {
        var versions = await _versions.GetAllForModuleAsync(moduleId, ct);
        if (versions.Count == 0) return null;

        return versions
            .OrderByDescending(v => ParseVersion(v.Version))
            .ThenByDescending(v => v.PublishedAt)
            .First()
            .Version;
    }

    private static (int Major, int Minor, int Patch) ParseVersion(string version)
    {
        var parts = version.Split('.');
        int Get(int i) => parts.Length > i && int.TryParse(parts[i], out var n) ? n : 0;
        return (Get(0), Get(1), Get(2));
    }

    private static async Task ExtractArchiveAsync(Stream archive, string destinationDir, CancellationToken ct)
    {
        if (Directory.Exists(destinationDir))
            Directory.Delete(destinationDir, recursive: true);
        Directory.CreateDirectory(destinationDir);

        // Buffer the (possibly non-seekable) stream, then gunzip into a tar stream for extraction.
        using var buffered = new MemoryStream();
        await archive.CopyToAsync(buffered, ct);
        buffered.Position = 0;

        using var gzip = new GZipStream(buffered, CompressionMode.Decompress);
        using var tar = new MemoryStream();
        await gzip.CopyToAsync(tar, ct);
        tar.Position = 0;

        await TarFile.ExtractToDirectoryAsync(tar, destinationDir, overwriteFiles: true, ct);
    }

    private record ModuleBlock(string Label, string Body);

    /// <summary>
    /// Splits configuration text into module blocks by matching each block header and
    /// counting braces to find the matching close, tolerating nested braces in the body.
    /// </summary>
    private static IEnumerable<ModuleBlock> ExtractModuleBlocks(string content)
    {
        foreach (Match header in ModuleHeaderRegex.Matches(content))
        {
            var label = header.Groups["label"].Value;
            var openBraceIndex = header.Index + header.Length - 1; // position of the '{'
            var depth = 0;
            var end = -1;

            for (var i = openBraceIndex; i < content.Length; i++)
            {
                if (content[i] == '{') depth++;
                else if (content[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        end = i;
                        break;
                    }
                }
            }

            if (end < 0) continue; // unbalanced; skip

            var body = content.Substring(openBraceIndex + 1, end - openBraceIndex - 1);
            yield return new ModuleBlock(label, body);
        }
    }
}

/// <summary>A parsed <c>module</c> block reference extracted from a Terraform configuration file.</summary>
public record ParsedModuleReference(string Label, string Source, string? Version);
