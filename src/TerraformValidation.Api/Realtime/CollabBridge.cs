using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Security;

namespace TerraformValidation.Api.Realtime;

/// <summary>
/// WebSocket bridge that backs realtime multiplayer collaboration on a Design by relaying CRDT
/// operations and presence between browser clients through a shared Redis pub/sub channel
/// (Requirements 12, 24). It mirrors the existing <see cref="TerminalBridge"/>/<c>WebSocketStream</c>
/// pattern: authorize before upgrading, then run a bidirectional relay until either side ends.
/// <para>
/// Route: <c>GET /api/v1/studio/designs/{designId}/collab</c> (WebSocket upgrade).
/// </para>
///
/// <h3>Authorization (performed BEFORE the socket is upgraded)</h3>
/// The caller must be authenticated, belong to the Design's organization, and hold at least
/// commenter access (AC 12.10, 24.6). Authorization reuses the pure access-decision predicates via
/// <see cref="ICollaborationService.AuthorizeAsync"/>: a cross-organization Design is answered 404
/// (existence is never disclosed across the tenant boundary), an under-privileged caller is 403,
/// and only a granted caller is upgraded.
///
/// <h3>Wire protocol</h3>
/// <list type="bullet">
///   <item>
///     <b>client → server</b>: <b>binary</b> frames are opaque CRDT updates (forwarded verbatim to
///     all other participants); <b>text</b> frames are small JSON control messages:
///     <c>{"type":"presence",...}</c> (cursor/selection/follow) and <c>{"type":"heartbeat"}</c>
///     (refreshes the presence TTL). See <see cref="CollabProtocol"/>.
///   </item>
///   <item>
///     <b>server → client</b>: a remote participant's CRDT update is delivered as a <b>binary</b>
///     frame; presence changes and leaves are delivered as <b>text</b> JSON frames
///     (<c>{"type":"presence","user":{...}}</c>, <c>{"type":"leave","userId":"..."}</c>). On join the
///     server first sends <c>{"type":"sync","participants":[...]}</c> with the current roster.
///   </item>
/// </list>
///
/// <h3>Presence lifecycle</h3>
/// Joining records presence in the shared store; the client heartbeat refreshes its per-member TTL.
/// On disconnect (normal close or socket error) the bridge removes the participant's presence
/// immediately, and the TTL is a backstop that expires a dropped participant within 5 seconds
/// (AC 12.9, 24.3).
/// </summary>
public static class CollabBridge
{
    private const int ReceiveBufferSize = 64 * 1024;

    /// <summary>
    /// Maps the collaboration WebSocket bridge route onto the application. Kept self-contained (a
    /// single extension method) so it composes alongside the sibling <see cref="TerminalBridge"/>
    /// and <see cref="LspBridge"/>.
    /// </summary>
    public static IEndpointConventionBuilder MapCollabBridge(this IEndpointRouteBuilder endpoints)
    {
        return endpoints
            .MapGet("/api/v1/studio/designs/{designId:guid}/collab", HandleAsync)
            .RequireAuthorization()
            .WithName("CollabBridge");
    }

    private static async Task HandleAsync(HttpContext context, Guid designId)
    {
        var logger = context.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("CollabBridge");

        // 1. Must be a WebSocket upgrade request.
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
            await context.Response.WriteAsync("This endpoint requires a WebSocket connection.");
            return;
        }

        // 2. Resolve the caller's identity and organization from claims / ambient org scope.
        if (!TryGetUserId(context.User, out var userId))
        {
            context.Response.StatusCode = (int)HttpStatusCode.Unauthorized;
            return;
        }

        var orgId = ResolveOrgId(context);

        // 3. Authorize BEFORE upgrading: >= commenter access within the same organization.
        var collab = context.RequestServices.GetRequiredService<ICollaborationService>();
        var decision = await collab.AuthorizeAsync(designId, userId, orgId, context.RequestAborted);
        switch (decision)
        {
            case AccessDecision.NotFound:
                // Cross-org or absent design: disclose nothing (AC 21.2, 24.6).
                context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                return;
            case AccessDecision.Denied:
                context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                return;
        }

        var displayName = context.User.FindFirst(ClaimTypes.Name)?.Value
                          ?? context.User.FindFirst("email")?.Value
                          ?? context.User.FindFirst(ClaimTypes.Email)?.Value;

        // 4. All checks passed — upgrade the connection.
        using var socket = await context.WebSockets.AcceptWebSocketAsync();

        CollabSession session;
        try
        {
            session = await collab.JoinAsync(designId, userId, orgId, displayName, context.RequestAborted);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Collaboration join failed for design {DesignId}", designId);
            await CloseSocketQuietlyAsync(socket, WebSocketCloseStatus.PolicyViolation, "join failed");
            return;
        }

        logger.LogInformation("Collaboration bridge established for design {DesignId} (user {UserId})", designId, userId);

        try
        {
            await SendTextAsync(socket, BuildSyncFrame(session), context.RequestAborted);
            await RelayAsync(socket, collab, designId, userId, context.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown (client disconnect / request aborted).
        }
        catch (WebSocketException ex)
        {
            logger.LogDebug(ex, "Collaboration bridge socket closed for design {DesignId}", designId);
        }
        finally
        {
            // Remove presence immediately; the TTL is a backstop for abnormal disconnects (AC 12.9).
            try
            {
                await collab.LeaveAsync(designId, userId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Collaboration leave cleanup failed for design {DesignId}", designId);
            }

            await CloseSocketQuietlyAsync(socket, WebSocketCloseStatus.NormalClosure, "collaboration closed");
            logger.LogInformation("Collaboration bridge closed for design {DesignId} (user {UserId})", designId, userId);
        }
    }

    /// <summary>
    /// Runs the bidirectional relay: remote frames from the Redis channel are written to this
    /// client's socket (skipping the client's own frames), while inbound socket frames drive CRDT
    /// broadcast and presence updates. Completes as soon as either direction ends, then tears down
    /// the other.
    /// </summary>
    private static async Task RelayAsync(
        WebSocket socket,
        ICollaborationService collab,
        Guid designId,
        Guid userId,
        CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var channelToClient = PumpChannelToClientAsync(socket, collab, designId, userId, linked.Token);
        var clientToChannel = PumpClientToChannelAsync(socket, collab, designId, userId, linked.Token);

        await Task.WhenAny(channelToClient, clientToChannel);

        linked.Cancel();
        try
        {
            await Task.WhenAll(channelToClient, clientToChannel);
        }
        catch (OperationCanceledException)
        {
            // Expected once the linked token is cancelled.
        }
    }

    /// <summary>
    /// Streams frames published on the Design's channel to this client, suppressing the client's own
    /// frames so a participant never receives an echo of their own op or presence.
    /// </summary>
    private static async Task PumpChannelToClientAsync(
        WebSocket socket,
        ICollaborationService collab,
        Guid designId,
        Guid userId,
        CancellationToken ct)
    {
        await foreach (var frame in collab.SubscribeAsync(designId, ct).WithCancellation(ct).ConfigureAwait(false))
        {
            if (frame.SenderUserId == userId)
                continue; // do not echo the participant's own frames back to them

            switch (frame.Kind)
            {
                case CollabFrameKind.Op:
                    if (frame.Payload.Length > 0)
                        await socket.SendAsync(frame.Payload, WebSocketMessageType.Binary, endOfMessage: true, ct)
                            .ConfigureAwait(false);
                    break;

                case CollabFrameKind.Presence:
                    await SendTextAsync(socket, BuildPresenceFrame(frame.Payload), ct).ConfigureAwait(false);
                    break;

                case CollabFrameKind.Leave:
                    await SendTextAsync(socket, BuildLeaveFrame(frame.SenderUserId), ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>
    /// Reads client frames: binary frames are broadcast as CRDT ops; text frames are parsed as
    /// control messages that refresh presence TTL (heartbeat) or update the participant's presence.
    /// </summary>
    private static async Task PumpClientToChannelAsync(
        WebSocket socket,
        ICollaborationService collab,
        Guid designId,
        Guid userId,
        CancellationToken ct)
    {
        var buffer = new byte[ReceiveBufferSize];
        using var message = new MemoryStream();

        while (!ct.IsCancellationRequested)
        {
            message.SetLength(0);

            WebSocketReceiveResult result;
            var messageType = WebSocketMessageType.Text;
            do
            {
                result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                messageType = result.MessageType;
                message.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (message.Length == 0)
                continue;

            if (messageType == WebSocketMessageType.Binary)
            {
                // Opaque CRDT update — broadcast verbatim to the rest of the session.
                var payload = message.ToArray();
                await collab.BroadcastOpAsync(designId, userId, payload, ct).ConfigureAwait(false);
                continue;
            }

            var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            if (!CollabProtocol.TryParseClientFrame(text, out var frame))
                continue;

            switch (frame.Type)
            {
                case CollabProtocol.CollabClientFrameType.Heartbeat:
                    await collab.HeartbeatAsync(designId, userId, ct).ConfigureAwait(false);
                    break;

                case CollabProtocol.CollabClientFrameType.Presence when frame.Presence is not null:
                    await collab.UpdatePresenceAsync(designId, userId, frame.Presence, ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    // ---------------------------------------------------------------- Server → client frame builders

    private static string BuildSyncFrame(CollabSession session)
    {
        var participants = JsonSerializer.Serialize(session.Participants, PresenceJson.Options);
        return $"{{\"type\":\"sync\",\"userId\":\"{session.UserId}\",\"color\":\"{session.Color}\",\"participants\":{participants}}}";
    }

    private static string BuildPresenceFrame(byte[] presenceJsonUtf8)
    {
        // The payload is a server-produced PresenceRecord JSON document; embed it verbatim.
        var record = Encoding.UTF8.GetString(presenceJsonUtf8);
        return $"{{\"type\":\"presence\",\"user\":{record}}}";
    }

    private static string BuildLeaveFrame(Guid userId)
        => $"{{\"type\":\"leave\",\"userId\":\"{userId}\"}}";

    // ---------------------------------------------------------------- Identity / org resolution

    /// <summary>Extracts the caller's user id from the standard identity claims.</summary>
    internal static bool TryGetUserId(ClaimsPrincipal user, out Guid userId)
    {
        var raw = user.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? user.FindFirst("sub")?.Value;
        return Guid.TryParse(raw, out userId);
    }

    /// <summary>
    /// Resolves the caller's organization from the JWT <c>org_id</c> claim, falling back to the
    /// <c>OrgId</c> item published by the org-scope middleware. Returns <see cref="Guid.Empty"/> when
    /// unavailable, which the access policy treats as no organization (a not-found decision).
    /// </summary>
    internal static Guid ResolveOrgId(HttpContext context)
    {
        var claim = context.User.FindFirst("org_id")?.Value;
        if (Guid.TryParse(claim, out var fromClaim))
            return fromClaim;

        if (context.Items.TryGetValue("OrgId", out var item)
            && item is string s
            && Guid.TryParse(s, out var fromItem))
        {
            return fromItem;
        }

        return Guid.Empty;
    }

    // ---------------------------------------------------------------- Socket helpers

    private static async Task SendTextAsync(WebSocket socket, string text, CancellationToken ct)
    {
        if (socket.State != WebSocketState.Open)
            return;
        var bytes = Encoding.UTF8.GetBytes(text);
        await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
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

    private static class PresenceJson
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
    }
}
