using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Security;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Realtime;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Redis-backed realtime collaboration service (Requirements 12, 24). It authorizes participants,
/// relays CRDT ops and presence over a per-Design Redis pub/sub channel (so multiple API instances
/// share one session), and keeps presence in a shared store keyed by Design.
///
/// <para>
/// <b>Authorization.</b> Every participant must belong to the Design's organization and hold at
/// least commenter access. The decision reuses the pure <see cref="DesignAccessPolicy"/> predicates
/// so a cross-organization request is reported as not-found and an under-privileged one is denied
/// (AC 12.10, 24.6, 21.1–21.6).
/// </para>
///
/// <para>
/// <b>Presence store.</b> Each participant's <see cref="PresenceRecord"/> is stored under its own
/// key with a short TTL, and the set of present members is tracked alongside. A heartbeat refreshes
/// the TTL; an explicit leave deletes the key immediately, and a lapsed heartbeat lets the key
/// expire within <see cref="PresenceTtlSeconds"/> seconds. Reads prune members whose key has
/// expired, so a snapshot never reports a stale participant beyond the TTL window (AC 12.9, 24.3).
/// </para>
/// </summary>
public sealed class CollaborationService : ICollaborationService
{
    /// <summary>
    /// Presence time-to-live. Bounded at 5 seconds so a disconnected participant's presence is gone
    /// within the 5-second window mandated by AC 12.9 / 24.3 even without an explicit leave.
    /// </summary>
    public const int PresenceTtlSeconds = 5;

    private static readonly TimeSpan PresenceTtl = TimeSpan.FromSeconds(PresenceTtlSeconds);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IConnectionMultiplexer _redis;
    private readonly IInfraDesignRepository _designRepository;
    private readonly ICommentReviewRepository _collaboratorRepository;
    private readonly ILogger<CollaborationService> _logger;
    private readonly TimeProvider _timeProvider;

    public CollaborationService(
        IConnectionMultiplexer redis,
        IInfraDesignRepository designRepository,
        ICommentReviewRepository collaboratorRepository,
        ILogger<CollaborationService> logger,
        TimeProvider? timeProvider = null)
    {
        _redis = redis ?? throw new ArgumentNullException(nameof(redis));
        _designRepository = designRepository ?? throw new ArgumentNullException(nameof(designRepository));
        _collaboratorRepository = collaboratorRepository ?? throw new ArgumentNullException(nameof(collaboratorRepository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // ---------------------------------------------------------------- Authorization (AC 12.10, 24.6)

    public async Task<AccessDecision> AuthorizeAsync(
        Guid designId, Guid userId, Guid requesterOrgId, CancellationToken ct = default)
    {
        var design = await _designRepository.GetByIdAsync(designId, ct);
        if (design is null)
            return AccessDecision.NotFound;

        // The Design owner holds implicit admin access; everyone else uses their collaborator grant.
        DesignRole? role = design.CreatedBy == userId
            ? DesignRole.Admin
            : await _collaboratorRepository.GetCollaboratorRoleAsync(designId, userId, ct);

        // Joining a session is a commenter-level capability (participants may at least observe and
        // comment); editing rights are enforced separately when applying graph mutations.
        return DesignAccessPolicy.Evaluate(requesterOrgId, design.OrganizationId, role, DesignAction.Comment);
    }

    // ---------------------------------------------------------------- Join / leave (AC 24.1, 24.2, 12.9)

    public async Task<CollabSession> JoinAsync(
        Guid designId, Guid userId, Guid requesterOrgId, string? displayName, CancellationToken ct = default)
    {
        var decision = await AuthorizeAsync(designId, userId, requesterOrgId, ct);
        switch (decision)
        {
            case AccessDecision.NotFound:
                throw new NotFoundException("Design", designId);
            case AccessDecision.Denied:
                throw new UnauthorizedAccessException(
                    $"User '{userId}' requires at least commenter access to design '{designId}' to collaborate.");
        }

        var color = PresenceColor.ForUser(userId);
        var record = new PresenceRecord
        {
            UserId = userId,
            CursorX = 0,
            CursorY = 0,
            Selection = Array.Empty<Guid>(),
            FollowTarget = null,
            Color = color,
            DisplayName = displayName,
            TimestampUnixMs = NowUnixMs(),
        };

        await WritePresenceAsync(designId, record, ct);
        await PublishAsync(designId, new CollabFrame(CollabFrameKind.Presence, userId, SerializePresence(record)));

        var participants = await GetPresenceAsync(designId, ct);
        _logger.LogInformation("User {UserId} joined collaboration session for design {DesignId}", userId, designId);
        return new CollabSession(designId, userId, color, participants);
    }

    public async Task LeaveAsync(Guid designId, Guid userId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        await db.KeyDeleteAsync(MemberKey(designId, userId));
        await db.SetRemoveAsync(MembersSetKey(designId), userId.ToString());

        await PublishAsync(designId, new CollabFrame(CollabFrameKind.Leave, userId, Array.Empty<byte>()));
        _logger.LogInformation("User {UserId} left collaboration session for design {DesignId}", userId, designId);
    }

    // ---------------------------------------------------------------- Heartbeat / presence (AC 12.2, 12.3, 24.3)

    public async Task HeartbeatAsync(Guid designId, Guid userId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var key = MemberKey(designId, userId);

        // Refresh the TTL only if the member key still exists; if it lapsed the client must rejoin.
        if (await db.KeyExpireAsync(key, PresenceTtl))
        {
            // Keep the member set entry alive for the same window so it does not outlive the record.
            await db.KeyExpireAsync(MembersSetKey(designId), PresenceTtl);
        }
    }

    public async Task UpdatePresenceAsync(
        Guid designId, Guid userId, PresenceState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        // Preserve identity-scoped fields (color/displayName) assigned at join time.
        var existing = await ReadPresenceAsync(designId, userId, ct);
        var record = new PresenceRecord
        {
            UserId = userId,
            CursorX = state.CursorX,
            CursorY = state.CursorY,
            Selection = state.Selection ?? Array.Empty<Guid>(),
            FollowTarget = state.FollowTarget,
            Color = existing?.Color ?? PresenceColor.ForUser(userId),
            DisplayName = existing?.DisplayName,
            TimestampUnixMs = NowUnixMs(),
        };

        await WritePresenceAsync(designId, record, ct);
        await PublishAsync(designId, new CollabFrame(CollabFrameKind.Presence, userId, SerializePresence(record)));
    }

    public async Task<IReadOnlyList<PresenceRecord>> GetPresenceAsync(Guid designId, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var members = await db.SetMembersAsync(MembersSetKey(designId));

        var result = new List<PresenceRecord>(members.Length);
        foreach (var member in members)
        {
            if (!Guid.TryParse((string?)member, out var userId))
            {
                await db.SetRemoveAsync(MembersSetKey(designId), member);
                continue;
            }

            var record = await ReadPresenceAsync(designId, userId, ct);
            if (record is null)
            {
                // The member's presence key expired (disconnect/lapsed heartbeat); prune the stale
                // set entry so the snapshot reflects presence within the TTL window (AC 12.9, 24.3).
                await db.SetRemoveAsync(MembersSetKey(designId), member);
                continue;
            }

            result.Add(record);
        }

        return result;
    }

    // ---------------------------------------------------------------- CRDT relay (AC 12.4, 12.5, 24.4)

    public async Task BroadcastOpAsync(
        Guid designId, Guid senderUserId, ReadOnlyMemory<byte> crdtUpdate, CancellationToken ct = default)
    {
        if (crdtUpdate.IsEmpty)
            return;

        await PublishAsync(designId, new CollabFrame(CollabFrameKind.Op, senderUserId, crdtUpdate.ToArray()));
    }

    public async IAsyncEnumerable<CollabFrame> SubscribeAsync(
        Guid designId, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var subscriber = _redis.GetSubscriber();
        var channel = OpsChannel(designId);
        var bridge = Channel.CreateUnbounded<CollabFrame>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

        await subscriber.SubscribeAsync(channel, (_, message) =>
        {
            if (message.IsNullOrEmpty)
                return;

            if (CollabWireProtocol.TryDecode((byte[])message!, out var frame))
                bridge.Writer.TryWrite(frame);
        });

        try
        {
            await foreach (var frame in bridge.Reader.ReadAllAsync(ct))
                yield return frame;
        }
        finally
        {
            await subscriber.UnsubscribeAsync(channel);
            bridge.Writer.TryComplete();
        }
    }

    // ---------------------------------------------------------------- Helpers

    private async Task PublishAsync(Guid designId, CollabFrame frame)
    {
        var subscriber = _redis.GetSubscriber();
        await subscriber.PublishAsync(OpsChannel(designId), CollabWireProtocol.Encode(frame));
    }

    private async Task WritePresenceAsync(Guid designId, PresenceRecord record, CancellationToken ct)
    {
        var db = _redis.GetDatabase();
        await db.StringSetAsync(MemberKey(designId, record.UserId), SerializePresence(record), PresenceTtl);
        await db.SetAddAsync(MembersSetKey(designId), record.UserId.ToString());
        // Bound the member set's lifetime so an idle Design leaves no residual key behind.
        await db.KeyExpireAsync(MembersSetKey(designId), PresenceTtl);
    }

    private async Task<PresenceRecord?> ReadPresenceAsync(Guid designId, Guid userId, CancellationToken ct)
    {
        var db = _redis.GetDatabase();
        var value = await db.StringGetAsync(MemberKey(designId, userId));
        if (value.IsNullOrEmpty)
            return null;

        try
        {
            return JsonSerializer.Deserialize<PresenceRecord>((string)value!, JsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Discarding malformed presence record for user {UserId} on design {DesignId}", userId, designId);
            return null;
        }
    }

    private static byte[] SerializePresence(PresenceRecord record)
        => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record, JsonOptions));

    private long NowUnixMs() => _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    private static string MemberKey(Guid designId, Guid userId) => $"presence:design:{designId}:member:{userId}";

    private static string MembersSetKey(Guid designId) => $"presence:design:{designId}:members";

    private static RedisChannel OpsChannel(Guid designId) => RedisChannel.Literal($"design:{designId}:ops");
}
