using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Auth;

namespace TerraformValidation.Api.Realtime;

/// <summary>
/// WebSocket bridge that relays LSP JSON-RPC traffic between a browser
/// <c>monaco-languageclient</c> and a per-workspace <c>terraform-ls</c> process.
/// <para>
/// Route: <c>GET /api/v1/workspaces/{workspaceId}/lsp</c> (WebSocket upgrade).
/// </para>
/// <para>
/// Authorization is performed <b>before</b> the socket is upgraded:
/// the endpoint requires the <c>OperatorOrAdmin</c> policy (via <c>RequireAuthorization</c>), and
/// the handler additionally verifies that the caller is authorized for the requested workspace.
/// Only after both checks pass and the workspace directory resolves does the handler attach a
/// terraform-ls session (<see cref="ILspProcessManager.AttachAsync"/>) and relay bytes
/// bidirectionally between the socket and the process stdio without altering payloads.
/// </para>
/// </summary>
public static class LspBridge
{
    /// <summary>
    /// Buffer size for the byte-relay pumps. LSP messages are Content-Length framed over stdio;
    /// the relay copies raw bytes and never needs to understand framing.
    /// </summary>
    private const int RelayBufferSize = 16 * 1024;

    /// <summary>
    /// Maps the LSP WebSocket bridge route onto the application. Kept self-contained (a single
    /// extension method) so it composes cleanly alongside sibling bridges (e.g. the terminal bridge).
    /// </summary>
    public static IEndpointConventionBuilder MapLspBridge(this IEndpointRouteBuilder endpoints)
    {
        return endpoints
            .MapGet("/api/v1/workspaces/{workspaceId:guid}/lsp", HandleAsync)
            .RequireAuthorization("OperatorOrAdmin")
            .WithName("LspBridge");
    }

    private static async Task HandleAsync(HttpContext context, Guid workspaceId)
    {
        var logger = context.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("LspBridge");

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
        //    Rejected with 403 BEFORE the connection is upgraded.
        var resolver = context.RequestServices.GetRequiredService<WorkspacePermissionResolver>();
        if (!await IsAuthorizedForWorkspaceAsync(context.User, workspaceId, resolver, context.RequestAborted))
        {
            context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
            return;
        }

        // 4. Resolve the confined workspace directory that becomes the terraform-ls root.
        var pathResolver = context.RequestServices.GetRequiredService<IWorkspacePathResolver>();
        var workspaceDir = pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);

        // 5. All checks passed — upgrade the connection.
        using var socket = await context.WebSockets.AcceptWebSocketAsync();

        var lspManager = context.RequestServices.GetRequiredService<ILspProcessManager>();
        await using var session = await lspManager.AttachAsync(workspaceId, workspaceDir, context.RequestAborted);

        logger.LogInformation("LSP bridge established for workspace {WorkspaceId}", workspaceId);

        try
        {
            using var clientStream = new WebSocketStream(socket);
            await RelayAsync(clientStream, session.Input, session.Output, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown (client disconnect / request aborted).
        }
        catch (WebSocketException ex)
        {
            logger.LogDebug(ex, "LSP bridge socket closed for workspace {WorkspaceId}", workspaceId);
        }
        finally
        {
            session.Detach();
            await CloseSocketQuietlyAsync(socket);
            logger.LogInformation("LSP bridge closed for workspace {WorkspaceId}", workspaceId);
        }
    }

    /// <summary>
    /// Determines whether <paramref name="user"/> may access <paramref name="workspaceId"/>.
    /// <para>
    /// Mirrors the workspace-permission model used elsewhere: an <c>admin</c> role short-circuits
    /// the check; an identified user must have some resolved access to the workspace. When no user
    /// identity is present on the request (e.g. the Development loopback bypass that already
    /// satisfied the <c>OperatorOrAdmin</c> policy) the workspace-level check is not applied.
    /// </para>
    /// </summary>
    internal static async Task<bool> IsAuthorizedForWorkspaceAsync(
        ClaimsPrincipal user,
        Guid workspaceId,
        WorkspacePermissionResolver resolver,
        CancellationToken ct)
    {
        if (user.IsInRole("admin"))
            return true;

        if (!TryGetUserId(user, out var userId))
        {
            // No authenticated identity: the OperatorOrAdmin policy gate has already run. In
            // deployed environments an identity is always present, so this branch only applies to
            // the Development loopback bypass, which is intentionally permissive.
            return !user.Identity?.IsAuthenticated ?? true;
        }

        var permissions = await resolver.ResolveAsync(userId, workspaceId, ct);
        return permissions is not null;
    }

    /// <summary>Extracts the caller's user id from the standard identity claims.</summary>
    internal static bool TryGetUserId(ClaimsPrincipal user, out Guid userId)
    {
        var raw = user.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? user.FindFirst("sub")?.Value;
        return Guid.TryParse(raw, out userId);
    }

    /// <summary>
    /// Relays bytes bidirectionally between a client stream and a server process's stdio: client
    /// input is forwarded to <paramref name="serverInput"/> (stdin) and server output read from
    /// <paramref name="serverOutput"/> (stdout) is forwarded back to the client. Payloads are never
    /// altered. The relay completes as soon as either direction ends, then tears down the other.
    /// </summary>
    internal static async Task RelayAsync(
        Stream clientStream,
        Stream serverInput,
        Stream serverOutput,
        CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var clientToServer = PumpAsync(clientStream, serverInput, linked.Token);
        var serverToClient = PumpAsync(serverOutput, clientStream, linked.Token);

        await Task.WhenAny(clientToServer, serverToClient);

        // One side finished (EOF / disconnect); cancel the other and let both unwind.
        linked.Cancel();
        try
        {
            await Task.WhenAll(clientToServer, serverToClient);
        }
        catch (OperationCanceledException)
        {
            // Expected once the linked token is cancelled.
        }
    }

    /// <summary>
    /// Copies bytes from <paramref name="source"/> to <paramref name="destination"/> until the
    /// source reaches end-of-stream, preserving byte order and content exactly (no framing,
    /// batching, or transformation). Flushes after every chunk so interactive LSP traffic is not
    /// buffered. This is the unit-testable core of the relay and takes two plain streams.
    /// </summary>
    internal static async Task PumpAsync(Stream source, Stream destination, CancellationToken ct)
    {
        var buffer = new byte[RelayBufferSize];
        while (true)
        {
            int read = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0)
                break; // end-of-stream / socket close

            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            await destination.FlushAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task CloseSocketQuietlyAsync(WebSocket socket)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bridge closed", timeout.Token);
        }
        catch
        {
            // Best-effort close.
        }
    }
}
