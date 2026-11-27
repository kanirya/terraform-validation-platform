using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class FilesystemBrowser : IFilesystemBrowser
{
    private readonly WorkspaceConfig _config;

    public FilesystemBrowser(IOptions<WorkspaceConfig> config)
    {
        _config = config.Value;
    }

    public Task<List<FilesystemEntryDto>> BrowseAsync(string? path = null, string? extensionFilter = null, CancellationToken ct = default)
    {
        var targetPath = path ?? (_config.AllowedRoots.Length > 0 ? _config.AllowedRoots[0] : throw new InvalidOperationException("No AllowedRoots configured."));

        // Resolve to full path
        var resolvedPath = Path.GetFullPath(targetPath);

        // Security: ensure resolved path is within an AllowedRoot
        ValidatePathSecurity(resolvedPath);

        if (!Directory.Exists(resolvedPath))
            throw new DirectoryNotFoundException($"Directory not found: {resolvedPath}");

        var entries = new List<FilesystemEntryDto>();

        // List directories (always included)
        foreach (var dir in Directory.GetDirectories(resolvedPath))
        {
            var dirInfo = new DirectoryInfo(dir);

            // Skip symlinks that resolve outside AllowedRoots
            if (dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                var linkTarget = dirInfo.ResolveLinkTarget(returnFinalTarget: true);
                if (linkTarget is not null && !IsWithinAllowedRoots(linkTarget.FullName))
                    continue;
            }

            entries.Add(new FilesystemEntryDto(
                Name: dirInfo.Name,
                FullPath: dirInfo.FullName,
                Type: EntryType.Directory,
                SizeBytes: null));
        }

        // List files, applying extension filter if provided
        var files = string.IsNullOrWhiteSpace(extensionFilter)
            ? Directory.GetFiles(resolvedPath)
            : Directory.GetFiles(resolvedPath, $"*{extensionFilter}");

        foreach (var file in files)
        {
            var fileInfo = new FileInfo(file);

            // Skip symlinks that resolve outside AllowedRoots
            if (fileInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                var linkTarget = fileInfo.ResolveLinkTarget(returnFinalTarget: true);
                if (linkTarget is not null && !IsWithinAllowedRoots(linkTarget.FullName))
                    continue;
            }

            entries.Add(new FilesystemEntryDto(
                Name: fileInfo.Name,
                FullPath: fileInfo.FullName,
                Type: EntryType.File,
                SizeBytes: fileInfo.Length));
        }

        return Task.FromResult(entries);
    }

    private void ValidatePathSecurity(string resolvedPath)
    {
        if (!IsWithinAllowedRoots(resolvedPath))
            throw new UnauthorizedAccessException($"Access denied: path '{resolvedPath}' is outside all configured AllowedRoots.");
    }

    private bool IsWithinAllowedRoots(string resolvedPath)
    {
        var normalizedPath = Path.GetFullPath(resolvedPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var root in _config.AllowedRoots)
        {
            var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // Match the root itself or a path below it; a plain prefix test would also accept
            // siblings such as "C:\source-old" for the root "C:\source".
            if (normalizedPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
