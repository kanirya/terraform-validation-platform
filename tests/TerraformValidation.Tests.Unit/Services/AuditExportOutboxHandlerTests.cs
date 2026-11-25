using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Unit.Services;

/// <summary>
/// Unit tests for the outbox-backed audit export path (Requirement 8.5): <see cref="AuditLogger"/>
/// enqueues an <c>audit.entry</c> event atomically with the audit row, and
/// <see cref="AuditExportOutboxHandler"/> delivers it through the existing
/// <see cref="IExportDestinationHandler"/> implementations, idempotently.
/// </summary>
public class AuditExportOutboxHandlerTests
{
    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"audit-export-outbox-{Guid.NewGuid():N}")
            .Options);

    private static AuditEntry NewEntry(Guid? orgId) => new()
    {
        Id = Guid.NewGuid(),
        Timestamp = new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc),
        UserId = "user-1",
        ActorEmail = "user-1@example.com",
        Operation = "workspace_created",
        Outcome = "success",
        OrganizationId = orgId,
        ResourceType = "workspace",
        ResourceId = Guid.NewGuid().ToString(),
    };

    private static ExportDestination Destination(Guid orgId, string type, bool active = true) => new()
    {
        Id = Guid.NewGuid(),
        OrganizationId = orgId,
        DestinationType = type,
        Name = $"{type}-dest",
        IsActive = active,
        CreatedAt = DateTime.UtcNow,
    };

    private static OutboxMessage MessageFor(AuditEntry entry) => OutboxMessage.For(
        aggregateId: entry.OrganizationId ?? entry.Id,
        eventType: AuditLogger.AuditEntryEventType,
        payload: entry);

    private static AuditExportOutboxHandler NewHandler(
        PlatformDbContext db,
        IExportDestinationRepository destinations,
        params IExportDestinationHandler[] handlers) =>
        new(destinations, handlers, new ProcessedEventStore(db), NullLogger<AuditExportOutboxHandler>.Instance);

    // ---------------------------------------------------------------------------------------
    // AuditLogger: audit row + audit.entry event are one unit of work
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task LogAsync_PersistsEntryAndEnqueuesAuditEntryEvent_InOneSave()
    {
        using var db = NewDb();
        var logger = new AuditLogger(
            new Infrastructure.Persistence.Repositories.AuditRepository(db),
            new OutboxWriter(db),
            NullLogger<AuditLogger>.Instance);

        var orgId = Guid.NewGuid();
        var entry = NewEntry(orgId);

        await logger.LogAsync(entry);

        Assert.Single(db.AuditEntries.AsNoTracking().ToList());

        var message = db.OutboxMessages.AsNoTracking().Single();
        Assert.Equal(AuditLogger.AuditEntryEventType, message.EventType);
        // Organization is the ordering key so an org's entries export in write order (Req 7.2).
        Assert.Equal(orgId, message.AggregateId);
        Assert.Equal(OutboxMessage.StatusPending, message.Status);

        // The payload is the audit entry itself, so the handler delivers the same bytes the
        // destination handlers always serialized.
        var payload = AuditExportOutboxHandler.DeserializePayload(message.Payload);
        Assert.Equal(entry.Id, payload.Id);
        Assert.Equal(entry.Operation, payload.Operation);
        Assert.Equal(orgId, payload.OrganizationId);
    }

    [Fact]
    public async Task LogAsync_AssignsIdAndTimestamp_WhenCallerLeftThemUnset()
    {
        using var db = NewDb();
        var logger = new AuditLogger(
            new Infrastructure.Persistence.Repositories.AuditRepository(db),
            new OutboxWriter(db),
            NullLogger<AuditLogger>.Instance);

        var entry = new AuditEntry { UserId = "u", Operation = "login", Outcome = "success" };

        await logger.LogAsync(entry);

        Assert.NotEqual(Guid.Empty, entry.Id);
        Assert.NotEqual(default, entry.Timestamp);
        // No organization: the entry's own id keeps the ordering key well defined.
        Assert.Equal(entry.Id, db.OutboxMessages.AsNoTracking().Single().AggregateId);
    }

    // ---------------------------------------------------------------------------------------
    // Handler: fan-out to every active destination through the existing handlers
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task HandleAsync_DeliversToEveryActiveDestination()
    {
        using var db = NewDb();
        var orgId = Guid.NewGuid();
        var s3 = Destination(orgId, "s3");
        var cw = Destination(orgId, "cloudwatch");
        var siem = Destination(orgId, "siem");
        var inactive = Destination(orgId, "s3", active: false);

        var s3Handler = new RecordingDestinationHandler("s3");
        var cwHandler = new RecordingDestinationHandler("cloudwatch");
        var siemHandler = new RecordingDestinationHandler("siem");

        var entry = NewEntry(orgId);
        var handler = NewHandler(
            db,
            new FakeDestinationRepository(s3, cw, siem, inactive),
            s3Handler, cwHandler, siemHandler);

        await handler.HandleAsync(MessageFor(entry), CancellationToken.None);

        Assert.Equal(entry.Id, Assert.Single(s3Handler.Delivered).Entries.Single().Id);
        Assert.Single(cwHandler.Delivered);
        Assert.Single(siemHandler.Delivered);
        // The inactive destination shares the "s3" type but must not receive a delivery.
        Assert.DoesNotContain(inactive.Id, s3Handler.Delivered.Select(d => d.Destination.Id));
    }

    [Fact]
    public async Task HandleAsync_DeliversSingleEntryBatchKeyedByTheStableEventId()
    {
        using var db = NewDb();
        var orgId = Guid.NewGuid();
        var dest = Destination(orgId, "s3");
        var s3Handler = new RecordingDestinationHandler("s3");
        var entry = NewEntry(orgId);
        var message = MessageFor(entry);

        await NewHandler(db, new FakeDestinationRepository(dest), s3Handler)
            .HandleAsync(message, CancellationToken.None);

        var delivery = Assert.Single(s3Handler.Delivered);
        Assert.Equal(1, delivery.Batch.EventCount);
        // Stable across delivery attempts, so a retry targets the same S3 key / CW stream.
        Assert.Equal(message.Id, delivery.Batch.Id);
        Assert.Equal(message.CreatedAt, delivery.Batch.CreatedAt);
        Assert.Equal(dest.Id, delivery.Batch.DestinationId);
    }

    [Fact]
    public async Task HandleAsync_IsNoOp_ForEntriesWithoutAnOrganization()
    {
        using var db = NewDb();
        var s3Handler = new RecordingDestinationHandler("s3");
        var repo = new FakeDestinationRepository();

        await NewHandler(db, repo, s3Handler)
            .HandleAsync(MessageFor(NewEntry(orgId: null)), CancellationToken.None);

        Assert.Empty(s3Handler.Delivered);
        Assert.Equal(0, repo.LookupCount);
    }

    [Fact]
    public async Task HandleAsync_SkipsDestinationTypesWithNoRegisteredHandler()
    {
        using var db = NewDb();
        var orgId = Guid.NewGuid();
        var s3Handler = new RecordingDestinationHandler("s3");

        await NewHandler(db, new FakeDestinationRepository(Destination(orgId, "s3"), Destination(orgId, "splunk")), s3Handler)
            .HandleAsync(MessageFor(NewEntry(orgId)), CancellationToken.None);

        Assert.Single(s3Handler.Delivered);
    }

    // ---------------------------------------------------------------------------------------
    // Idempotency under at-least-once redelivery (Requirement 7.1)
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task HandleAsync_DoesNotDeliverTwice_WhenTheSameMessageIsRedelivered()
    {
        using var db = NewDb();
        var orgId = Guid.NewGuid();
        var dest = Destination(orgId, "s3");
        var s3Handler = new RecordingDestinationHandler("s3");
        var repo = new FakeDestinationRepository(dest);
        var message = MessageFor(NewEntry(orgId));

        var handler = NewHandler(db, repo, s3Handler);
        await handler.HandleAsync(message, CancellationToken.None);
        await handler.HandleAsync(message, CancellationToken.None);
        await handler.HandleAsync(message, CancellationToken.None);

        Assert.Single(s3Handler.Delivered);
    }

    [Fact]
    public async Task HandleAsync_RethrowsAndReleasesTheClaim_SoARetryReDeliversTheFailedDestination()
    {
        using var db = NewDb();
        var orgId = Guid.NewGuid();
        var dest = Destination(orgId, "s3");
        var s3Handler = new RecordingDestinationHandler("s3") { FailuresRemaining = 1 };
        var message = MessageFor(NewEntry(orgId));

        var handler = NewHandler(db, new FakeDestinationRepository(dest), s3Handler);

        // First attempt fails: the drain worker sees the exception and schedules a retry.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.HandleAsync(message, CancellationToken.None));
        Assert.Empty(s3Handler.Delivered);

        // The retry must actually deliver: a failed delivery may not consume the idempotency claim.
        await handler.HandleAsync(message, CancellationToken.None);
        Assert.Single(s3Handler.Delivered);
    }

    [Fact]
    public async Task HandleAsync_KeepsSucceededDestinations_WhenAnotherDestinationFails()
    {
        using var db = NewDb();
        var orgId = Guid.NewGuid();
        var s3Handler = new RecordingDestinationHandler("s3");
        var cwHandler = new RecordingDestinationHandler("cloudwatch") { FailuresRemaining = 1 };
        var message = MessageFor(NewEntry(orgId));

        var handler = NewHandler(
            db,
            new FakeDestinationRepository(Destination(orgId, "s3"), Destination(orgId, "cloudwatch")),
            s3Handler, cwHandler);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.HandleAsync(message, CancellationToken.None));

        Assert.Single(s3Handler.Delivered);
        Assert.Empty(cwHandler.Delivered);

        // On retry only the destination that failed is re-attempted; S3 keeps its claim.
        await handler.HandleAsync(message, CancellationToken.None);

        Assert.Single(s3Handler.Delivered);
        Assert.Single(cwHandler.Delivered);
    }

    // ---------------------------------------------------------------------------------------
    // Payload contract
    // ---------------------------------------------------------------------------------------

    [Fact]
    public void EventType_IsTheAuditEntryDispatchKey()
    {
        using var db = NewDb();
        Assert.Equal("audit.entry", NewHandler(db, new FakeDestinationRepository()).EventType);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void DeserializePayload_Throws_OnEmptyPayload(string? payload)
    {
        Assert.Throws<InvalidOperationException>(() => AuditExportOutboxHandler.DeserializePayload(payload));
    }

    [Fact]
    public void DeserializePayload_Throws_OnNullJsonLiteral()
    {
        Assert.Throws<InvalidOperationException>(() => AuditExportOutboxHandler.DeserializePayload("null"));
    }

    [Fact]
    public void DeserializePayload_RoundTripsTheEntryDeliveredToDestinations()
    {
        var entry = NewEntry(Guid.NewGuid());
        entry.Details = new Dictionary<string, object> { ["name"] = "prod", ["count"] = 3 };

        var round = AuditExportOutboxHandler.DeserializePayload(JsonSerializer.Serialize(entry));

        Assert.Equal(entry.Id, round.Id);
        Assert.Equal(entry.Timestamp, round.Timestamp);
        Assert.Equal(entry.ActorEmail, round.ActorEmail);
        Assert.Equal(entry.ResourceId, round.ResourceId);
        Assert.Equal(entry.OrganizationId, round.OrganizationId);
        Assert.NotNull(round.Details);
        Assert.Equal(2, round.Details!.Count);
    }

    // ---------------------------------------------------------------------------------------
    // Test doubles
    // ---------------------------------------------------------------------------------------

    private sealed record Delivery(ExportDestination Destination, AuditExportBatch Batch, IReadOnlyList<AuditEntry> Entries);

    private sealed class RecordingDestinationHandler : IExportDestinationHandler
    {
        public RecordingDestinationHandler(string destinationType) => DestinationType = destinationType;

        public string DestinationType { get; }

        /// <summary>Number of upcoming delivery attempts that should throw before succeeding.</summary>
        public int FailuresRemaining { get; set; }

        public List<Delivery> Delivered { get; } = new();

        public Task<ConnectivityResult> TestConnectivityAsync(ExportDestination destination, CancellationToken ct = default)
            => Task.FromResult(ConnectivityResult.Ok());

        public Task DeliverBatchAsync(ExportDestination destination, AuditExportBatch batch, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
        {
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new InvalidOperationException($"{DestinationType} delivery failed");
            }

            Delivered.Add(new Delivery(destination, batch, entries.ToList()));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDestinationRepository : IExportDestinationRepository
    {
        private readonly List<ExportDestination> _destinations;

        public FakeDestinationRepository(params ExportDestination[] destinations)
            => _destinations = destinations.ToList();

        public int LookupCount { get; private set; }

        public Task<List<ExportDestination>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
        {
            LookupCount++;
            return Task.FromResult(_destinations.Where(d => d.OrganizationId == orgId).ToList());
        }

        public Task<ExportDestination?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_destinations.FirstOrDefault(d => d.Id == id));

        public Task<ExportDestination> AddAsync(ExportDestination destination, CancellationToken ct = default)
        {
            _destinations.Add(destination);
            return Task.FromResult(destination);
        }

        public Task UpdateAsync(ExportDestination destination, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _destinations.RemoveAll(d => d.Id == id);
            return Task.CompletedTask;
        }
    }
}
