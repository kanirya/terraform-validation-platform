using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 3: Workspace Path Confinement
///
/// For any requested path (including relative, absolute, and traversal forms such as `../`,
/// symlink-like, and mixed-separator inputs) and any workspace directory, the workspace path
/// resolver SHALL either reject the request or return an absolute path that lies within the
/// resolved Workspace_Directory; it SHALL never return a path outside that directory.
///
/// Component under test: WorkspacePathResolver.TryResolvePath.
///
/// Validates: Requirements 3.3, 4.3
/// </summary>
public class WorkspacePathConfinementPropertyTests
{
    // An absolute base so Path.GetFullPath is deterministic (independent of the current
    // working directory) for every generated workspace directory.
    private static readonly string WorkspaceRootBase =
        Path.Combine(Path.GetTempPath(), "ws-confinement-test");

    // Path segments used to build a variety of (always absolute) workspace directories.
    private static Gen<string> SegmentGen() =>
        Gen.Elements("a", "b", "modules", "vpc", "sub", "dir1", "app");

    private static Gen<string> WorkspaceDirGen() =>
        Gen.Choose(1, 3).SelectMany(depth =>
            Gen.ListOf(SegmentGen(), depth).Select(segs =>
            {
                var parts = new List<string> { WorkspaceRootBase };
                parts.AddRange(segs);
                return Path.Combine(parts.ToArray());
            }));

    /// <summary>
    /// Adversarial relative-path inputs spanning every escape technique named by the property:
    /// benign nested paths, `../` traversals of varying depth, absolute paths (Windows drive,
    /// Unix root, UNC), mixed `/` and `\` separators, embedded `..` segments, sibling-prefix
    /// escapes, and empty strings.
    /// </summary>
    private static Gen<string> RelativePathGen()
    {
        var benign = Gen.Elements(
            "main.tf",
            "a/b/c.tf",
            "modules/vpc/main.tf",
            "sub/nested/file.txt",
            "");

        var traversal = Gen.Elements(
            "..",
            "../",
            "../..",
            "../../..",
            "../../../../etc",
            "../sibling/file.tf");

        var absolute = Gen.Elements(
            @"C:\Windows\System32\drivers\etc\hosts",
            "/etc/passwd",
            "/",
            @"D:\data\file.txt",
            @"\\server\share\secret.txt");

        var mixed = Gen.Elements(
            @"a/b\c",
            @"..\../x",
            @"sub\..\..\out",
            @"a\b/../../..");

        var embedded = Gen.Elements(
            "a/../../../etc",
            "sub/../../out",
            "dir/./../../escape",
            "a/b/../../../../root",
            "../app-evil/file.tf");

        return Gen.OneOf(benign, traversal, absolute, mixed, embedded);
    }

    // Exercise both guard modes: allowWorkspaceRoot true (root permitted) and false
    // (only strict descendants permitted), matching the two behaviors the resolver exposes.
    private static Gen<(string WorkspaceDir, string RelativePath, bool AllowRoot)> CaseGen() =>
        WorkspaceDirGen().SelectMany(ws =>
            RelativePathGen().SelectMany(rel =>
                Gen.Elements(true, false).Select(allow => (ws, rel, allow))));

    [Property(MaxTest = 200)]
    public Property ResolvedPathNeverEscapesWorkspaceDirectory()
    {
        return Prop.ForAll(Arb.From(CaseGen()), input =>
        {
            var (workspaceDir, relativePath, allowRoot) = input;
            var resolver = new WorkspacePathResolver();

            // Rejection is always a valid outcome: the resolver may refuse any request.
            if (!resolver.TryResolvePath(workspaceDir, relativePath, out var absolutePath, allowRoot))
                return true;

            // When it accepts, independently re-normalize both sides and assert containment.
            var fullDir = Path.GetFullPath(workspaceDir);
            var normalized = Path.GetFullPath(absolutePath);

            var isWorkspaceRoot = string.Equals(normalized, fullDir, StringComparison.Ordinal);
            var isDescendant = normalized.StartsWith(
                fullDir + Path.DirectorySeparatorChar, StringComparison.Ordinal);

            // When the workspace root itself is disallowed, an accepted path must be a
            // strict descendant, never the root directory.
            if (!allowRoot && isWorkspaceRoot)
                return false;

            // The core invariant: an accepted path is the workspace root or a descendant of it,
            // and therefore never lies outside the workspace directory.
            return isWorkspaceRoot || isDescendant;
        });
    }
}
