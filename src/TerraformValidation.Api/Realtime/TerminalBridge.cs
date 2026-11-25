using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.Api.Realtime;

/// <summary>
/// WebSocket bridge that backs the integrated terminal by relaying traffic between a browser
/// <c>xterm.js</c> client and a per-workspace pseudo-terminal (PTY) shell process.
/// <para>
/// Route: <c>GET /api/v1/workspaces/{workspaceId}/terminal</c> (WebSocket upgrade).
/// </para>
///
/// <h3>Authorization (performed BEFORE the socket is upgraded)</h3>
/// The endpoint requires the <c>OperatorOrAdmin</c> policy (via <c>RequireAuthorization</c>).
/// The handler then verifies the caller is authorized for the requested workspace (reusing
/// <see cref="LspBridge.IsAuthorizedForWorkspaceAsync"/>) and that the workspace directory
/// resolves — a missing workspace is 404 and an unauthorized caller is 403, both before upgrade.
/// The per-user concurrency cap is also pre-checked before upgrade and answered with 429; the
/// authoritative check happens atomically inside <see cref="IPtyProcessManager.CreateAsync"/>,
/// whose <see cref="PtySessionLimitExceededException"/> is mapped to a client-facing error frame
/// and a policy-violation close (see below).
///
/// <h3>Wire protocol (documented here so the xterm frontend — task 17.1 — conforms)</h3>
/// Unlike the raw byte LSP relay, the terminal multiplexes control and data, so a small framing
/// is used:
/// <list type="bullet">
///   <item>
///     <b>client → server</b>: JSON <b>text</b> frames only. Two shapes are recognized:
///     <c>{"type":"input","data":"&lt;utf8 text&gt;"}</c> (keystrokes/paste; <c>data</c> is a
///     UTF-8 string forwarded verbatim to the shell stdin) and
///     <c>{"type":"resize","cols":&lt;int&gt;,"rows":&lt;int&gt;}</c> (window resize). Frames of
///     any other/unknown shape are ignored.
///   </item>
///   <item>
///     <b>server → client</b>: raw shell output as <b>binary</b> frames, byte-for-byte, with no
///     transformation (xterm writes these straight to the emulator). Before an early rejection
///     close the server may send a single JSON <b>text</b> frame
///     <c>{"type":"error","message":"..."}</c> so the UI can surface the reason.
///   </item>
/// </list>
/// The initial terminal size may be supplied via the <c>cols</c>/<c>rows</c> query string
/// (defaults 80×24); the client should still send a <c>resize</c> frame once the emulator has
/// measured its container.
///
/// <h3>Command auditing</h3>
/// A PTY streams individual keystrokes, so there is no discrete "command" event. To satisfy the
/// audit requirement (4.4/4.5) the bridge accumulates the user's <c>input</c> bytes per session
/// (<see cref="CommandLineAccumulator"/>, which also honors backspace) and flushes a
/// <c>terminal.command</c> audit entry each time a newline-terminated line is submitted (Enter).
/// On session creation a <c>terminal.session.start</c> entry (user id, workspace id, session id,
/// start time) is recorded. Auditing is best-effort relative to shell line editing and is not a
/// security boundary — command confinement is enforced by the workspace-rooted PTY and the
/// optional allow-list in the process manager.
///
/// <h3>Teardown</h3>
/// On disconnect (normal close or socket error) the <see cref="IPtySession"/> is disposed, which
/// terminates the shell. The process manager also self-removes the session from the registry on
/// the shell's <c>Exited</c> event; the process reaper is a backstop for abnormal disconnects.
/// </summary>
public static class TerminalBridge
{
    private const int ReceiveBufferSize = 16 * 1024;
    private const int DefaultCols = 80;
    private const int DefaultRows = 24;

    /// <summary>Carriage return sent to the shell to execute an admitted command line.</summary>
    private static readonly byte[] ExecuteLineBytes = { (byte)'\r' };

    /// <summary>Ctrl-C (ETX) sent to abandon the current input line so a denied command never executes.</summary>
    private static readonly byte[] AbandonLineBytes = { 0x03 };

    /// <summary>
    /// Maps the terminal WebSocket bridge route onto the application. Kept self-contained (a single
    /// extension method) so it composes cleanly alongside the sibling <see cref="LspBridge"/>.
    /// </summary>
    public static IEndpointConventionBuilder MapTerminalBridge(this IEndpointRouteBuilder endpoints)
    {
        return endpoints
            .MapGet("/api/v1/workspaces/{workspaceId:guid}/terminal", HandleAsync)
            .RequireAuthorization("OperatorOrAdmin")
            .WithName("TerminalBridge");
    }

    private static async Task HandleAsync(HttpContext context, Guid workspaceId)
    {
        var logger = context.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("TerminalBridge");

        // 1. Must be a WebSocket upgrade request.
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
            await context.Response.WriteAsync("This endpoint requires a WebSocket connection.");
            return;
        }

        // 2. Resolve the workspace. A missing workspace is a 404 (before upgrade).
        var workspaceRepo = context.RequestServices.GetRequiredService<IWorkspaceRepository>();
        var workspace = await workspaceRepo.GetByIdAsync(workspaceId, context.RequestAborted);
        if (workspace is null)
        {
            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        // 3. Workspace access authorization (in addition to the OperatorOrAdmin policy gate).
        //    Rejected with 403 BEFORE the connection is upgraded. Reuses the LSP bridge's resolver.
        var resolver = context.RequestServices.GetRequiredService<WorkspacePermissionResolver>();
        if (!await LspBridge.IsAuthorizedForWorkspaceAsync(context.User, workspaceId, resolver, context.RequestAborted))
        {
            context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            return;
        }

        // 4. Resolve the confined workspace directory that becomes the shell's working directory.
        var pathResolver = context.RequestServices.GetRequiredService<IWorkspacePathResolver>();
        var workspaceDir = pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

        // 5. Determine the owning user id (used for the concurrency cap and audit attribution).
        LspBridge.TryGetUserId(context.User, out var userId);

        var ptyManager = context.RequestServices.GetRequiredService<IPtyProcessManager>();
        var terminalConfig = context.RequestServices
            .GetRequiredService<IOptionsMonitor<TerminalRuntimeConfig>>().CurrentValue;
        var maxPerUser = Math.Max(1, terminalConfig.MaxConcurrentPerUser);

        // 6. Pre-upgrade concurrency check. A clean 429 avoids upgrading a socket we would only
        //    immediately reject. CreateAsync re-checks atomically to close the race window.
        if (userId != Guid.Empty && ptyManager.ActiveSessionCount(userId) >= maxPerUser)
        {
            context.Response.StatusCode = (int)HttpStatusCode.TooManyRequests;
            await context.Response.WriteAsync(
                $"Terminal session limit reached ({maxPerUser} concurrent session(s) per user).");
            return;
        }

        var (cols, rows) = ReadInitialSize(context.Request.Query);
        var allowList = terminalConfig.AllowList is { Length: > 0 } ? terminalConfig.AllowList : null;

        // 7. All pre-upgrade checks passed — upgrade the connection.
        using var socket = await context.WebSockets.AcceptWebSocketAsync();

        IPtySession session;
        try
        {
            session = await ptyManager.CreateAsync(
                new PtyRequest(userId, workspaceId, workspaceDir, terminalConfig.DefaultShell, cols, rows, allowList),
                context.RequestAborted);
        }
        catch (PtySessionLimitExceededException ex)
        {
            // Lost the concurrency race after upgrade: tell the client and close politely.
            logger.LogInformation(ex, "Terminal rejected for workspace {WorkspaceId}: concurrency cap", workspaceId);
            await SendErrorFrameAsync(socket, ex.Message, context.RequestAborted);
            await CloseSocketQuietlyAsync(socket, WebSocketCloseStatus.PolicyViolation, "session limit reached");
            return;
        }

        var auditLogger = context.RequestServices.GetRequiredService<IAuditLogger>();
        await LogSessionStartAsync(auditLogger, userId, workspaceId, session.SessionId, context.RequestAborted);

        logger.LogInformation(
            "Terminal bridge established for workspace {WorkspaceId} (session {SessionId})",
            workspaceId, session.SessionId);

        // The command gate enforces the allow-list default posture and workspace path confinement
        // at each command submission (Requirement 20.2–20.4). It is always present in production so
        // path confinement applies even when no allow-list is configured.
        var commandGate = new TerminalCommandGate(allowList, workspaceDir, pathResolver);

        try
        {
            await RelayAsync(socket, session, entry => LogCommandAsync(
                auditLogger, userId, workspaceId, session.SessionId, entry, context.RequestAborted),
                context.RequestAborted, commandGate);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown (client disconnect / request aborted).
        }
        catch (WebSocketException ex)
        {
            logger.LogDebug(ex, "Terminal bridge socket closed for workspace {WorkspaceId}", workspaceId);
        }
        finally
        {
            // Disposing the session terminates the shell; the manager self-removes on Exited.
            await session.DisposeAsync();
            await CloseSocketQuietlyAsync(socket, WebSocketCloseStatus.NormalClosure, "terminal closed");
            logger.LogInformation(
                "Terminal bridge closed for workspace {WorkspaceId} (session {SessionId})",
                workspaceId, session.SessionId);
        }
    }

    /// <summary>
    /// Runs the bidirectional relay: JSON control frames from the client drive shell input and
    /// resize, while raw shell output is streamed back to the client as binary frames. Completes
    /// as soon as either direction ends, then tears down the other. This is the testable seam that
    /// property test 10.2 exercises against a fake <see cref="IPtySession"/> loopback.
    /// </summary>
    internal static async Task RelayAsync(
        WebSocket socket,
        IPtySession session,
        Func<string, Task> onCommandSubmitted,
        CancellationToken ct,
        TerminalCommandGate? commandGate = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var clientStream = new WebSocketStream(socket);

        // When a command gate is supplied, input is enforced at each command submission. Without a
        // gate (e.g. the byte-integrity relay tests) input is forwarded verbatim via the accumulator
        // path, preserving exact byte-for-byte relay semantics.
        var accumulator = new CommandLineAccumulator();
        var clientToPty = commandGate is null
            ? PumpClientToPtyAsync(socket, session, accumulator, onCommandSubmitted, linked.Token)
            : PumpClientToPtyGatedAsync(socket, session, commandGate, onCommandSubmitted, linked.Token);
        var ptyToClient = PumpPtyToClientAsync(session, clientStream, linked.Token);

        await Task.WhenAny(clientToPty, ptyToClient);

        // One side finished (EOF / disconnect); cancel the other and let both unwind.
        linked.Cancel();
        try
        {
            await Task.WhenAll(clientToPty, ptyToClient);
        }
        catch (OperationCanceledException)
        {
            // Expected once the linked token is cancelled.
        }
    }

    /// <summary>
    /// Reads full client text messages, parses them as control frames, forwards <c>input</c> bytes
    /// to the shell stdin (also feeding the command accumulator for audit) and applies <c>resize</c>
    /// frames. Returns when the client sends a Close frame or the token is cancelled.
    /// </summary>
    private static async Task PumpClientToPtyAsync(
        WebSocket socket,
        IPtySession session,
        CommandLineAccumulator accumulator,
        Func<string, Task> onCommandSubmitted,
        CancellationToken ct)
    {
        var buffer = new byte[ReceiveBufferSize];
        using var message = new MemoryStream();

        while (!ct.IsCancellationRequested)
        {
            message.SetLength(0);

            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                message.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (message.Length == 0)
                continue;

            var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            if (!TerminalProtocol.TryParseControlFrame(text, out var frame))
                continue;

            switch (frame.Type)
            {
                case TerminalProtocol.FrameType.Input:
                    var data = frame.Data ?? string.Empty;
                    if (data.Length == 0)
                        break;
                    await session.WriteAsync(Encoding.UTF8.GetBytes(data), ct).ConfigureAwait(false);
                    foreach (var command in accumulator.Append(data))
                        await onCommandSubmitted(command).ConfigureAwait(false);
                    break;

                case TerminalProtocol.FrameType.Resize:
                    session.Resize(frame.Cols, frame.Rows);
                    break;
            }
        }
    }

    /// <summary>
    /// The hardened variant of <see cref="PumpClientToPtyAsync"/>. It forwards keystrokes and
    /// line-editing verbatim, but intercepts each completed command line: a command permitted by
    /// the <see cref="TerminalCommandGate"/> has its Enter forwarded so the shell executes it,
    /// while a denied command has its line abandoned (Ctrl-C) before the Enter reaches the shell and
    /// the client is told why. Every completed command is still reported to
    /// <paramref name="onCommandSubmitted"/> for audit, matching the unguarded path.
    /// </summary>
    private static async Task PumpClientToPtyGatedAsync(
        WebSocket socket,
        IPtySession session,
        TerminalCommandGate commandGate,
        Func<string, Task> onCommandSubmitted,
        CancellationToken ct)
    {
        var buffer = new byte[ReceiveBufferSize];
        using var message = new MemoryStream();
        var processor = new GatedInputProcessor();

        while (!ct.IsCancellationRequested)
        {
            message.SetLength(0);

            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                message.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (message.Length == 0)
                continue;

            var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            if (!TerminalProtocol.TryParseControlFrame(text, out var frame))
                continue;

            switch (frame.Type)
            {
                case TerminalProtocol.FrameType.Input:
                    var data = frame.Data ?? string.Empty;
                    if (data.Length == 0)
                        break;

                    foreach (var op in processor.Process(data))
                    {
                        if (op.IsSubmission)
                        {
                            var command = op.SubmittedCommand!;
                            var (allowed, reason) = commandGate.Evaluate(command);
                            if (allowed)
                            {
                                // Send the withheld Enter so the shell runs the admitted command.
                                await session.WriteAsync(ExecuteLineBytes, ct).ConfigureAwait(false);
                            }
                            else
                            {
                                // Abandon the typed line so nothing executes, then explain the block.
                                await session.WriteAsync(AbandonLineBytes, ct).ConfigureAwait(false);
                                await SendErrorFrameAsync(socket, reason, ct).ConfigureAwait(false);
                            }

                            await onCommandSubmitted(command).ConfigureAwait(false);
                        }
                        else if (!string.IsNullOrEmpty(op.ForwardText))
                        {
                            await session.WriteAsync(Encoding.UTF8.GetBytes(op.ForwardText), ct).ConfigureAwait(false);
                        }
                    }

                    break;

                case TerminalProtocol.FrameType.Resize:
                    session.Resize(frame.Cols, frame.Rows);
                    break;
            }
        }
    }

    /// <summary>
    /// Streams raw shell output to the client as binary frames, byte-for-byte. Flushes after every
    /// chunk so interactive output is not buffered.
    /// </summary>
    private static async Task PumpPtyToClientAsync(IPtySession session, WebSocketStream clientStream, CancellationToken ct)
    {
        await foreach (var chunk in session.ReadAllAsync(ct).WithCancellation(ct).ConfigureAwait(false))
        {
            if (chunk.IsEmpty)
                continue;
            await clientStream.WriteAsync(chunk, ct).ConfigureAwait(false);
            await clientStream.FlushAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Reads the optional initial terminal size from the query string, clamped to sane bounds.</summary>
    internal static (int Cols, int Rows) ReadInitialSize(IQueryCollection query)
    {
        int cols = DefaultCols;
        int rows = DefaultRows;
        if (int.TryParse(query["cols"], out var c) && c > 0)
            cols = Math.Clamp(c, 1, 1000);
        if (int.TryParse(query["rows"], out var r) && r > 0)
            rows = Math.Clamp(r, 1, 1000);
        return (cols, rows);
    }

    private static async Task LogSessionStartAsync(
        IAuditLogger auditLogger, Guid userId, Guid workspaceId, Guid sessionId, CancellationToken ct)
    {
        await auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow,
            UserId = userId.ToString(),
            Operation = "terminal.session.start",
            Outcome = "success",
            ResourceType = "workspace",
            ResourceId = workspaceId.ToString(),
            Details = new Dictionary<string, object>
            {
                ["workspaceId"] = workspaceId.ToString(),
                ["sessionId"] = sessionId.ToString(),
                ["startTime"] = DateTime.UtcNow.ToString("O"),
            },
        }, ct);
    }

    private static async Task LogCommandAsync(
        IAuditLogger auditLogger, Guid userId, Guid workspaceId, Guid sessionId, string command, CancellationToken ct)
    {
        await auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow,
            UserId = userId.ToString(),
            Operation = "terminal.command",
            Outcome = "success",
            ResourceType = "workspace",
            ResourceId = workspaceId.ToString(),
            Details = new Dictionary<string, object>
            {
                ["workspaceId"] = workspaceId.ToString(),
                ["sessionId"] = sessionId.ToString(),
                ["command"] = command,
            },
        }, ct);
    }

    private static async Task SendErrorFrameAsync(WebSocket socket, string message, CancellationToken ct)
    {
        if (socket.State != WebSocketState.Open)
            return;
        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { type = "error", message });
            await socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, ct);
        }
        catch
        {
            // Best-effort notification.
        }
    }

    private static async Task CloseSocketQuietlyAsync(WebSocket socket, WebSocketCloseStatus status, string description)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseAsync(status, description, timeout.Token);
        }
        catch
        {
            // Best-effort close.
        }
    }
}
