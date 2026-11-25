namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Manages the lifecycle of <c>terraform-ls</c> language-server processes, one per workspace.
/// <para>
/// Implementations start a language server rooted at a workspace directory on first attach and
/// return the already-running instance on subsequent attaches (reference-counting), so multiple
/// editor sessions for the same workspace share a single process. Idle shutdown is scheduled when
/// the last consumer detaches.
/// </para>
/// </summary>
public interface ILspProcessManager
{
    /// <summary>
    /// Starts a <c>terraform-ls</c> process rooted at <paramref name="workspaceDir"/> for the
    /// given workspace, or returns the running instance if one already exists, incrementing its
    /// reference count.
    /// </summary>
    /// <param name="workspaceId">The workspace identifier the language server is scoped to.</param>
    /// <param name="workspaceDir">The resolved workspace directory that becomes the language server root.</param>
    /// <param name="ct">A token used to cancel the attach operation.</param>
    /// <returns>An <see cref="ILspSession"/> exposing the process stdio streams.</returns>
    Task<ILspSession> AttachAsync(Guid workspaceId, string workspaceDir, CancellationToken ct);
}

/// <summary>
/// A reference-counted handle to a running <c>terraform-ls</c> process, exposing its standard
/// input/output streams for LSP JSON-RPC relay.
/// </summary>
public interface ILspSession : IAsyncDisposable
{
    /// <summary>The stream used to write LSP messages to the <c>terraform-ls</c> process stdin.</summary>
    Stream Input { get; }

    /// <summary>The stream used to read LSP messages from the <c>terraform-ls</c> process stdout.</summary>
    Stream Output { get; }

    /// <summary>
    /// Decrements the session reference count. The last detach schedules idle shutdown of the
    /// underlying language-server process.
    /// </summary>
    void Detach();
}
