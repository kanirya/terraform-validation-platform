namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Manages the lifecycle of pseudo-terminal (PTY) shell sessions that back the
/// integrated terminal.
/// <para>
/// Implementations own the cross-platform PTY spawning concern (ConPTY/winpty on
/// Windows, forkpty on Linux/macOS) so the platform difference is isolated to a single
/// Infrastructure class. Each created <see cref="IPtySession"/> is confined to its
/// workspace directory and counted against the per-user concurrency cap.
/// </para>
/// </summary>
public interface IPtyProcessManager
{
    /// <summary>
    /// Creates a new PTY session for the given request, spawning the configured shell
    /// with its working directory set to the resolved workspace directory.
    /// </summary>
    /// <param name="request">The parameters describing the session to create.</param>
    /// <param name="ct">A token to cancel session creation.</param>
    /// <returns>The created, live <see cref="IPtySession"/>.</returns>
    Task<IPtySession> CreateAsync(PtyRequest request, CancellationToken ct);

    /// <summary>
    /// Returns the number of currently active PTY sessions owned by the given user,
    /// used to enforce the per-user concurrency cap.
    /// </summary>
    /// <param name="userId">The owning user's identifier.</param>
    /// <returns>The count of live sessions for the user.</returns>
    int ActiveSessionCount(Guid userId);
}

/// <summary>
/// Describes the parameters required to create a <see cref="IPtySession"/>.
/// </summary>
/// <param name="UserId">The identifier of the user requesting the session.</param>
/// <param name="WorkspaceId">The identifier of the workspace the session is scoped to.</param>
/// <param name="WorkspaceDir">The resolved, workspace-confined working directory for the shell.</param>
/// <param name="Shell">The shell program to spawn (e.g. <c>pwsh</c>, <c>cmd</c>, or <c>bash</c>).</param>
/// <param name="Cols">The initial terminal column count.</param>
/// <param name="Rows">The initial terminal row count.</param>
/// <param name="AllowList">
/// An optional list of permitted base programs. When non-null, only commands whose base
/// program is a member of this list may be executed.
/// </param>
public sealed record PtyRequest(
    Guid UserId,
    Guid WorkspaceId,
    string WorkspaceDir,
    string Shell,
    int Cols,
    int Rows,
    IReadOnlyList<string>? AllowList);

/// <summary>
/// A single live pseudo-terminal session. Disposing the session terminates the
/// underlying shell process.
/// </summary>
public interface IPtySession : IAsyncDisposable
{
    /// <summary>
    /// The unique identifier of this session.
    /// </summary>
    Guid SessionId { get; }

    /// <summary>
    /// Writes raw input bytes to the PTY's standard input.
    /// </summary>
    /// <param name="input">The bytes to forward to the shell.</param>
    /// <param name="ct">A token to cancel the write.</param>
    ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct);

    /// <summary>
    /// Resizes the pseudo-terminal to the given dimensions.
    /// </summary>
    /// <param name="cols">The new column count.</param>
    /// <param name="rows">The new row count.</param>
    void Resize(int cols, int rows);

    /// <summary>
    /// Asynchronously streams the raw output bytes produced by the PTY until the
    /// session ends.
    /// </summary>
    /// <param name="ct">A token to stop reading.</param>
    /// <returns>An async sequence of output byte chunks.</returns>
    IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAllAsync(CancellationToken ct);

    /// <summary>
    /// Raised when the underlying shell process exits.
    /// </summary>
    event EventHandler? Exited;
}
