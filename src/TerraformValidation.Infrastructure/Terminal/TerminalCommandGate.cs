using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Terminal;

/// <summary>
/// The terminal sandbox's command-admission decision. It combines the two client-facing
/// enforcement rules for an integrated-terminal command line (Requirement 20):
/// <list type="bullet">
///   <item>
///     <b>Command allow-list default posture (20.2):</b> when a <c>Command_Allow_List</c> is
///     configured, only commands whose base program is on the list may execute; everything
///     else is denied. An unconfigured (empty) allow-list imposes no restriction, preserving
///     the platform's existing terminal semantics.
///   </item>
///   <item>
///     <b>Workspace path confinement (20.3, 20.4):</b> every path referenced by the command
///     is validated through <see cref="IWorkspacePathResolver.TryResolvePath"/>; a path that
///     escapes the workspace directory (absolute, traversal, or mixed-separator) is denied.
///   </item>
/// </list>
/// <para>
/// The decision is pure with respect to its inputs and delegates to the side-effect-free
/// predicates on <see cref="PtySessionRegistry"/> so it can be reused and property tested.
/// The <see cref="TerraformValidation.Api"/> terminal bridge evaluates a completed command
/// line against this gate at each newline submission and refuses to let a denied line execute.
/// </para>
/// </summary>
public sealed class TerminalCommandGate
{
    private readonly IReadOnlyList<string>? _allowList;
    private readonly string _workspaceDirectory;
    private readonly IWorkspacePathResolver _pathResolver;

    /// <summary>
    /// Creates a gate for a single terminal session.
    /// </summary>
    /// <param name="allowList">
    /// The configured command allow-list, or <c>null</c>/empty for no allow-list restriction.
    /// </param>
    /// <param name="workspaceDirectory">The confined workspace directory the session is rooted at.</param>
    /// <param name="pathResolver">The resolver enforcing the workspace traversal guard.</param>
    public TerminalCommandGate(
        IReadOnlyList<string>? allowList,
        string workspaceDirectory,
        IWorkspacePathResolver pathResolver)
    {
        _allowList = allowList;
        _workspaceDirectory = workspaceDirectory ?? string.Empty;
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
    }

    /// <summary>
    /// Evaluates a completed command line, returning whether it may execute and, when denied,
    /// a client-facing reason describing why.
    /// </summary>
    /// <param name="commandLine">The full command line submitted by the client.</param>
    /// <returns>
    /// A tuple whose <c>Allowed</c> flag is <c>true</c> when the command may execute; otherwise
    /// <c>false</c> with a human-readable <c>Reason</c>.
    /// </returns>
    public (bool Allowed, string Reason) Evaluate(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            // A blank submission carries no program to admit or deny; let the shell handle it.
            return (true, string.Empty);
        }

        if (!PtySessionRegistry.IsCommandAllowed(_allowList, commandLine))
        {
            var program = PtySessionRegistry.ExtractBaseProgram(commandLine) ?? commandLine.Trim();
            return (false, $"Command '{program}' is not permitted by the terminal allow-list.");
        }

        if (!PtySessionRegistry.AreReferencedPathsConfined(_workspaceDirectory, _pathResolver, commandLine))
        {
            return (false, "Command references a path outside the workspace directory and was blocked.");
        }

        return (true, string.Empty);
    }
}
