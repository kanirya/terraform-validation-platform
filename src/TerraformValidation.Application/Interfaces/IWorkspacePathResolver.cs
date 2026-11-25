namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Resolves and validates workspace-confined absolute file-system paths.
/// <para>
/// This abstraction centralizes the per-workspace path isolation logic that was
/// previously duplicated inside <c>CodeController</c> (the private <c>ResolveWorkDir</c>
/// helper plus the repeated path-traversal guard). It is intended to be reused by any
/// component that touches workspace files (file endpoints, content search, terminal,
/// language server bridge) so the confinement rules live in exactly one place.
/// </para>
/// </summary>
public interface IWorkspacePathResolver
{
    /// <summary>
    /// Resolves the on-disk directory that backs a workspace. When an isolated
    /// per-workspace sandbox directory exists it is used; otherwise the workspace's
    /// configured Terraform directory path is returned.
    /// </summary>
    /// <param name="workspaceId">The workspace identifier.</param>
    /// <param name="terraformDirectoryPath">The workspace's configured Terraform directory path.</param>
    /// <returns>The base directory within which all workspace file operations must stay.</returns>
    string ResolveWorkspaceDirectory(Guid workspaceId, string terraformDirectoryPath);

    /// <summary>
    /// Resolves <paramref name="relativePath"/> against <paramref name="workspaceDirectory"/>
    /// and validates that the result stays confined to the workspace directory, rejecting
    /// traversal (<c>..</c>), absolute, and mixed-separator escapes.
    /// </summary>
    /// <param name="workspaceDirectory">The resolved workspace directory (see <see cref="ResolveWorkspaceDirectory"/>).</param>
    /// <param name="relativePath">The caller-supplied path, interpreted relative to the workspace directory.</param>
    /// <param name="absolutePath">
    /// When the method returns <c>true</c>, the confined absolute path; otherwise
    /// <see cref="string.Empty"/>.
    /// </param>
    /// <param name="allowWorkspaceRoot">
    /// When <c>true</c> (the default), a path resolving to the workspace directory itself is
    /// considered valid. When <c>false</c>, only paths strictly inside the workspace directory
    /// are accepted. This preserves the two distinct guard behaviors from the original controller.
    /// </param>
    /// <returns>
    /// <c>true</c> and a confined <paramref name="absolutePath"/> when the path is safe;
    /// otherwise <c>false</c>.
    /// </returns>
    bool TryResolvePath(
        string workspaceDirectory,
        string relativePath,
        out string absolutePath,
        bool allowWorkspaceRoot = true);
}
