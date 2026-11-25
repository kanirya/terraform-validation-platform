namespace TerraformValidation.Infrastructure.Lsp;

/// <summary>
/// Abstraction over launching a <c>terraform-ls</c> language-server process. Introduced so the
/// process-lifecycle logic in <see cref="TerraformLsProcessManager"/> (reference-counting, idle
/// shutdown, bounded restart policy, exit detection) can be unit-tested without spawning a real
/// operating-system process.
/// </summary>
public interface ILspProcessLauncher
{
    /// <summary>
    /// Launches a new <c>terraform-ls serve</c> process rooted at <paramref name="workspaceDir"/>.
    /// </summary>
    /// <param name="workspaceDir">The resolved workspace directory that becomes the server root/working directory.</param>
    /// <returns>A handle exposing the process stdio streams and exit signalling.</returns>
    ILspProcessHandle Launch(string workspaceDir);
}

/// <summary>
/// A handle to a running language-server process, exposing its standard input/output streams and
/// exit lifecycle. Disposing the handle terminates the underlying process.
/// </summary>
public interface ILspProcessHandle : IDisposable
{
    /// <summary>The stream connected to the process stdin (LSP messages are written here).</summary>
    Stream Input { get; }

    /// <summary>The stream connected to the process stdout (LSP messages are read from here).</summary>
    Stream Output { get; }

    /// <summary>True once the underlying process has exited.</summary>
    bool HasExited { get; }

    /// <summary>Raised when the underlying process exits (normally or abnormally).</summary>
    event EventHandler? Exited;

    /// <summary>Forcibly terminates the underlying process if it is still running.</summary>
    void Kill();
}
