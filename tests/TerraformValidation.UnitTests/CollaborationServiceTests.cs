using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using TerraformValidation.Api.Realtime;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Security;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Realtime;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the collaboration backend (task 8.1). They cover the security-critical
/// authorization mapping in <see cref="CollaborationService.AuthorizeAsync"/> (org isolation + the
/// commenter-or-higher requirement, AC 12.10/24.6) and the pure wire seams the bridge relies on:
/// the Redis frame codec (<see cref="CollabWireProtocol"/>), the client control-frame parser
/// (<see cref="CollabProtocol"/>), and stable presence colors (<see cref="PresenceColor"/>).
/// </summary>
public class CollaborationServiceTests
{
    // ---------------------------------------------------------------- Authorization (AC 12.10, 24.6)

    [Fact]
    public async Task Authorize_CrossOrg_IsNotFound()
    {
        var orgA = Guid.NewGuid();
        var orgB = Guid.NewGuid();
        var design = new InfraDesign { Id = Guid.NewGuid(), OrganizationId = orgA, CreatedBy = Guid.NewGuid(), Name = "d" };
        var svc = NewService(design, role: DesignRole.Admin);

        var decision = await svc.AuthorizeAsync(design.Id, Guid.NewGuid(), requesterOrgId: orgB);

        // A foreign-org design must be indistinguishable from a missing one (AC 21.2, 24.6).
        Assert.Equal(AccessDecision.NotFound, decision);
    }

    [Fact]
    public async Task Authorize_MissingDesign_IsNotFound()
    {
        var svc = NewService(design: null, role: null);

        var decision = await svc.AuthorizeAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(AccessDecision.NotFound, decision);
    }

    [Fact]
    public async Task Authorize_SameOrg_NoGrant_IsDenied()
    {
        var org = Guid.NewGuid();
        var design = new InfraDesign { Id = Guid.NewGuid(), OrganizationId = org, CreatedBy = Guid.NewGuid(), Name = "d" };
        var svc = NewService(design, role: null); // no collaborator grant

        var decision = await svc.AuthorizeAsync(design.Id, Guid.NewGuid(), requesterOrgId: org);

        Assert.Equal(AccessDecision.Denied, decision);
    }

    [Fact]
    public async Task Authorize_SameOrg_Viewer_IsDenied()
    {
        var org = Guid.NewGuid();
        var design = new InfraDesign { Id = Guid.NewGuid(), OrganizationId = org, CreatedBy = Guid.NewGuid(), Name = "d" };
        var svc = NewService(design, role: DesignRole.Viewer); // below commenter

        var decision = await svc.AuthorizeAsync(design.Id, Guid.NewGuid(), requesterOrgId: org);

        Assert.Equal(AccessDecision.Denied, decision);
    }

    [Theory]
    [InlineData(DesignRole.Commenter)]
    [InlineData(DesignRole.Editor)]
    [InlineData(DesignRole.Admin)]
    public async Task Authorize_SameOrg_CommenterOrHigher_IsGranted(DesignRole role)
    {
        var org = Guid.NewGuid();
        var design = new InfraDesign { Id = Guid.NewGuid(), OrganizationId = org, CreatedBy = Guid.NewGuid(), Name = "d" };
        var svc = NewService(design, role);

        var decision = await svc.AuthorizeAsync(design.Id, Guid.NewGuid(), requesterOrgId: org);

        Assert.Equal(AccessDecision.Granted, decision);
    }

    [Fact]
    public async Task Authorize_Owner_IsGranted_WithoutExplicitGrant()
    {
        var org = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var design = new InfraDesign { Id = Guid.NewGuid(), OrganizationId = org, CreatedBy = owner, Name = "d" };
        var svc = NewService(design, role: null); // owner needs no explicit collaborator row

        var decision = await svc.AuthorizeAsync(design.Id, owner, requesterOrgId: org);

        Assert.Equal(AccessDecision.Granted, decision);
    }

    // ---------------------------------------------------------------- Redis frame codec

    [Fact]
    public void WireProtocol_OpFrame_RoundTrips()
    {
        var sender = Guid.NewGuid();
        var payload = new byte[] { 1, 2, 3, 250, 0, 128 };
        var frame = new CollabFrame(CollabFrameKind.Op, sender, payload);

        var encoded = CollabWireProtocol.Encode(frame);
        Assert.True(CollabWireProtocol.TryDecode(encoded, out var decoded));

        Assert.Equal(CollabFrameKind.Op, decoded.Kind);
        Assert.Equal(sender, decoded.SenderUserId);
        Assert.Equal(payload, decoded.Payload);
    }

    [Fact]
    public void WireProtocol_LeaveFrame_RoundTrips_WithEmptyPayload()
    {
        var sender = Guid.NewGuid();
        var frame = new CollabFrame(CollabFrameKind.Leave, sender, Array.Empty<byte>());

        var encoded = CollabWireProtocol.Encode(frame);
        Assert.True(CollabWireProtocol.TryDecode(encoded, out var decoded));

        Assert.Equal(CollabFrameKind.Leave, decoded.Kind);
        Assert.Equal(sender, decoded.SenderUserId);
        Assert.Empty(decoded.Payload);
    }

    [Fact]
    public void WireProtocol_TruncatedBuffer_FailsToDecode()
    {
        // Shorter than the fixed header can never be a valid frame.
        var tooShort = new byte[CollabWireProtocol.HeaderSize - 1];
        Assert.False(CollabWireProtocol.TryDecode(tooShort, out _));
    }

    [Fact]
    public void WireProtocol_UnknownKind_FailsToDecode()
    {
        var buffer = new byte[CollabWireProtocol.HeaderSize];
        buffer[0] = 200; // not a defined CollabFrameKind
        Assert.False(CollabWireProtocol.TryDecode(buffer, out _));
    }

    // ---------------------------------------------------------------- Client control-frame parsing

    [Fact]
    public void ClientProtocol_ParsesHeartbeat()
    {
        Assert.True(CollabProtocol.TryParseClientFrame("{\"type\":\"heartbeat\"}", out var frame));
        Assert.Equal(CollabProtocol.CollabClientFrameType.Heartbeat, frame.Type);
        Assert.Null(frame.Presence);
    }

    [Fact]
    public void ClientProtocol_ParsesPresence_WithSelectionAndFollow()
    {
        var followTarget = Guid.NewGuid();
        var selected = Guid.NewGuid();
        var json = $"{{\"type\":\"presence\",\"cursorX\":12.5,\"cursorY\":-4,\"selection\":[\"{selected}\"],\"followTarget\":\"{followTarget}\"}}";

        Assert.True(CollabProtocol.TryParseClientFrame(json, out var frame));
        Assert.Equal(CollabProtocol.CollabClientFrameType.Presence, frame.Type);
        Assert.NotNull(frame.Presence);
        Assert.Equal(12.5, frame.Presence!.CursorX);
        Assert.Equal(-4, frame.Presence.CursorY);
        Assert.Equal(new[] { selected }, frame.Presence.Selection);
        Assert.Equal(followTarget, frame.Presence.FollowTarget);
    }

    [Fact]
    public void ClientProtocol_Presence_DefaultsAndIgnoresBadSelectionEntries()
    {
        // Missing cursor numbers default to 0; non-guid selection entries are dropped.
        var json = "{\"type\":\"presence\",\"selection\":[\"not-a-guid\",123]}";

        Assert.True(CollabProtocol.TryParseClientFrame(json, out var frame));
        Assert.Equal(0d, frame.Presence!.CursorX);
        Assert.Empty(frame.Presence.Selection);
        Assert.Null(frame.Presence.FollowTarget);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"type\":\"unknown\"}")]
    [InlineData("{\"nope\":true}")]
    public void ClientProtocol_RejectsMalformedOrUnknownFrames(string text)
    {
        Assert.False(CollabProtocol.TryParseClientFrame(text, out _));
    }

    // ---------------------------------------------------------------- Presence color

    [Fact]
    public void PresenceColor_IsStableForSameUser()
    {
        var user = Guid.NewGuid();
        Assert.Equal(PresenceColor.ForUser(user), PresenceColor.ForUser(user));
    }

    [Fact]
    public void PresenceColor_IsAlwaysAHexColor()
    {
        for (int i = 0; i < 50; i++)
        {
            var color = PresenceColor.ForUser(Guid.NewGuid());
            Assert.Matches("^#[0-9A-Fa-f]{6}$", color);
        }
    }

    [Fact]
    public void PresenceRecord_SerializesWithCamelCaseForClientEmbedding()
    {
        // The bridge embeds the stored presence JSON verbatim in server->client frames, so the
        // stored shape must be camelCase as the client expects.
        var record = new PresenceRecord
        {
            UserId = Guid.NewGuid(),
            CursorX = 1,
            CursorY = 2,
            Color = "#E6194B",
            TimestampUnixMs = 123,
        };
        var json = JsonSerializer.Serialize(record, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        Assert.Contains("\"userId\"", json);
        Assert.Contains("\"cursorX\"", json);
        Assert.DoesNotContain("\"UserId\"", json);
    }

    // ---------------------------------------------------------------- Helpers

    private static CollaborationService NewService(InfraDesign? design, DesignRole? role)
        => new(
            NullMultiplexer(),
            new FakeDesignRepo(design),
            new FakeCollaboratorRepo(role),
            NullLogger<CollaborationService>.Instance);

    /// <summary>
    /// A do-nothing <see cref="IConnectionMultiplexer"/> for tests that exercise only the
    /// authorization path, which never touches Redis. Every member returns its default.
    /// </summary>
    private static IConnectionMultiplexer NullMultiplexer()
        => DispatchProxy.Create<IConnectionMultiplexer, NullMultiplexerProxy>();

    public class NullMultiplexerProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
    }

    private sealed class FakeDesignRepo : IInfraDesignRepository
    {
        private readonly InfraDesign? _design;
        public FakeDesignRepo(InfraDesign? design) => _design = design;

        public Task<InfraDesign?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_design);
        public Task<InfraDesign?> GetByIdWithGraphAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_design);
        public Task<List<InfraDesign>> GetByOrganizationAsync(Guid orgId, int offset = 0, int limit = 50, CancellationToken ct = default) => Task.FromResult(new List<InfraDesign>());
        public Task<InfraDesign> AddAsync(InfraDesign design, CancellationToken ct = default) => Task.FromResult(design);
        public Task UpdateAsync(InfraDesign design, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveGraphAsync(Guid designId, List<DesignNode> nodes, List<DesignEdge> edges, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeCollaboratorRepo : ICommentReviewRepository
    {
        private readonly DesignRole? _role;
        public FakeCollaboratorRepo(DesignRole? role) => _role = role;

        public Task<DesignRole?> GetCollaboratorRoleAsync(Guid designId, Guid userId, CancellationToken ct = default)
            => Task.FromResult(_role);

        public Task<DesignComment?> GetCommentAsync(Guid commentId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<DesignComment>> GetCommentsByDesignAsync(Guid designId, bool includeResolved, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<DesignComment> AddCommentAsync(DesignComment comment, CancellationToken ct = default) => throw new NotImplementedException();
        public Task UpdateCommentAsync(DesignComment comment, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CommentReply> AddReplyAsync(CommentReply reply, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<CommentReply>> GetRepliesAsync(Guid commentId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ReviewState?> GetReviewStateAsync(Guid designId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ReviewState> AddReviewStateAsync(ReviewState state, CancellationToken ct = default) => throw new NotImplementedException();
        public Task UpdateReviewStateAsync(ReviewState state, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
