using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Default <see cref="IWorkspacePathResolver"/> implementation. The logic is promoted
/// verbatim from the original <c>CodeController.ResolveWorkDir</c> helper and its repeated
/// path-traversal guard so existing behavior is preserved exactly.
/// </summary>
public sealed class WorkspacePathResolver : IWorkspacePathResolver
{
    private const string IsolatedRootFolder = "tf-platform-workspaces";

    public string ResolveWorkspaceDirectory(Guid workspaceId, string terraformDirectoryPath)
    {
        var isolated = Path.Combine(Path.GetTempPath(), IsolatedRootFolder, workspaceId.ToString());
        return Directory.Exists(isolated) ? isolated : terraformDirectoryPath;
    }

    public bool TryResolvePath(
        string workspaceDirectory,
        string relativePath,
        out string absolutePath,
        bool allowWorkspaceRoot = true)
    {
        var fullDir = Path.GetFullPath(workspaceDirectory);
        var resolved = Path.GetFullPath(Path.Combine(workspaceDirectory, relativePath));

        // Security: ensure the resolved path stays within the workspace directory.
        var withinChildren = resolved.StartsWith(fullDir + Path.DirectorySeparatorChar);
        var isWorkspaceRoot = resolved == fullDir;

        if (withinChildren || (allowWorkspaceRoot && isWorkspaceRoot))
        {
            absolutePath = resolved;
            return true;
        }

        absolutePath = string.Empty;
        return false;
    }
}
