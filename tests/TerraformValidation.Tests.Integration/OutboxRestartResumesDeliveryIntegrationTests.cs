using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Workers;
using Xunit.Abstractions;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Feature: platform-hardening - outbox restart integration test.
///
/// Requirement 6.3: "WHEN the Platform restarts, THE Outbox_Worker SHALL resume delivery of Outbox
/// records that were pending before the restart."
///
/// <para>
/// The test models a crash/restart cycle against a real PostgreSQL instance (Testcontainers),
/// because durability across a process restart is a property of the database rows, not of any
/// in-process state:
/// </para>
/// <list type="number">
/// <item>Process A enqueues messages for several aggregates through <see cref="OutboxWriter"/> and
/// commits them.</item>
/// <item>Process A starts draining, delivers a couple of rows, one row is left mid-backoff with an
/// elapsed <c>next_retry_at</c>, then the process "crashes": its <see cref="PlatformDbContext"/>,
/// drainer and worker instance are disposed/discarded with messages still pending.</item>
/// <item>Process B - a completely fresh context, <see cref="OutboxDrainer"/> and
/// <see cref="OutboxDrainBackgroundService"/> instance, i.e. the restarted process - runs a single
/// drain pass.</item>
/// </list>
///
/// <para>
/// After the restart pass, every record that was pending before the crash is delivered, records
/// already delivered before the crash are not redelivered (Requirement 7.3), and per-aggregate
/// delivery order is ascending by persisted sequence (Requirement 7.2).
/// </para>
///
/// <para>
/// Docker is optional locally: when the engine is unreachable the container-backed assertions are
/// skipped with a clear message, and <see cref="ContainerAvailability_IsReported"/> always records
/// whether they actually executed.
/// </para>
///
/// Validates: Requirements 6.3
/// </summary>
[Trait("Feature", "platform-hardening")]
[Collection(PostgresContainerCollection.Name)]
public class OutboxRestartResumesDeliveryIntegrationTests
{
    private const string EventTypeRunApplied = "run.applied";
    private const string EventTypeAuditEntry = "audit.entry";

    /// <summary>Aggregates enqueued before the simulated crash.</summary>
    private const int AggregateCount = 3;

    /// <summary>Messages enqueued per aggregate.</summary>
    private const int MessagesPerAggregate = 4;

    private readonly PostgresContainerFixture _postgres;
    private readonly ITestOutputHelper _output;

    public OutboxRestartResumesDeliveryIntegrationTests(
        PostgresContainerFixture postgres,
        ITestOutputHelper output)
    {
        _postgres = postgres;
        _output = output;
    }

    [Fact]
    public async Task PendingOutboxRecords_ResumeDelivery_AfterProcessRestart()
    {
        if (!_postgres.Available)
        {
            _output.WriteLine(SkipMessage);
            return;
        }

        // The drain worker claims by table state, not by test ownership, so the shared container's
        // outbox is emptied first. Tests in this collection never run concurrently, so this only
        // clears rows other classes already finished asserting on.
        await ResetOutboxTablesAsync();

        // -----------------------------------------------------------------------------------
        // 1. Process A: enqueue and commit (state change + outbox row in one transaction)
        // -----------------------------------------------------------------------------------
        var enqueued = await EnqueueAsync();

        // -----------------------------------------------------------------------------------
        // 2. Process A: partial progress, then crash without draining the rest
        // -----------------------------------------------------------------------------------
        var (deliveredBeforeCrash, backedOffId) = await MakePartialProgressThenCrashAsync();

        var pendingBeforeRestart = enqueued
            .Where(m => !deliveredBeforeCrash.Contains(m.Id))
            .Select(m => m.Id)
            .ToHashSet();

        Assert.NotEmpty(deliveredBeforeCrash);
        Assert.NotEmpty(pendingBeforeRestart);

        var stateBeforeRestart = await ReadStateAsync(enqueued.Select(m => m.Id));
        Assert.All(pendingBeforeRestart, id =>
            Assert.Equal(OutboxMessage.StatusPending, stateBeforeRestart[id].Status));

        var deliveredAtBeforeRestart = deliveredBeforeCrash
            .ToDictionary(id => id, id => stateBeforeRestart[id].DeliveredAt);

        // -----------------------------------------------------------------------------------
        // 3. Restarted process: fresh context + drainer + worker instance, one drain pass
        // -----------------------------------------------------------------------------------
        var handled = new List<Guid>();

        await using (var restartedDb = _postgres.CreateDbContext())
        {
            var restartedDrainer = new OutboxDrainer(restartedDb);
            var restartedWorker = NewWorker();
            var handlers = new IOutboxMessageHandler[]
            {
                new RecordingHandler(EventTypeRunApplied, handled),
                new RecordingHandler(EventTypeAuditEntry, handled),
            };

            await restartedWorker.DrainOnceAsync(restartedDrainer, handlers, CancellationToken.None);
        }

        // -----------------------------------------------------------------------------------
        // Assertions
        // -----------------------------------------------------------------------------------
        var stateAfterRestart = await ReadStateAsync(enqueued.Select(m => m.Id));

        // Requirement 6.3: every record pending before the restart is delivered afterwards.
        var stillPending = pendingBeforeRestart
            .Where(id => stateAfterRestart[id].Status != OutboxMessage.StatusDelivered)
            .ToList();

        Assert.True(
            stillPending.Count == 0,
            $"{stillPending.Count} of {pendingBeforeRestart.Count} records pending before the restart " +
            $"were not delivered by the restarted worker: {string.Join(", ", stillPending)}");

        Assert.All(pendingBeforeRestart, id => Assert.NotNull(stateAfterRestart[id].DeliveredAt));

        // The restarted worker handled exactly the pending set: nothing missed, nothing extra.
        Assert.Equal(
            pendingBeforeRestart.OrderBy(id => id).ToList(),
            handled.Distinct().OrderBy(id => id).ToList());
        Assert.Equal(pendingBeforeRestart.Count, handled.Count);

        // A record that had a backoff scheduled before the crash resumes once the delay elapsed,
        // and its retry history is preserved across the restart.
        Assert.Contains(backedOffId, handled);
        Assert.True(stateAfterRestart[backedOffId].RetryCount > 0);
        Assert.Null(stateAfterRestart[backedOffId].NextRetryAt);

        // Requirement 7.3: records already delivered before the crash are not redelivered - their
        // original delivery timestamps are untouched.
        foreach (var id in deliveredBeforeCrash)
        {
            Assert.DoesNotContain(id, handled);
            Assert.Equal(OutboxMessage.StatusDelivered, stateAfterRestart[id].Status);
            Assert.Equal(deliveredAtBeforeRestart[id], stateAfterRestart[id].DeliveredAt);
        }

        // Requirement 7.2: per-aggregate delivery order is ascending by persisted sequence.
        foreach (var group in handled
                     .Select(id => stateAfterRestart[id])
                     .GroupBy(m => m.AggregateId))
        {
            var sequences = group.Select(m => m.Sequence).ToList();
            Assert.Equal(sequences.OrderBy(s => s).ToList(), sequences);
        }

        // Nothing failed its way into the dead-letter store during the restart pass.
        await using (var verify = _postgres.CreateDbContext())
        {
            Assert.Equal(0, await verify.DeadLetterMessages.AsNoTracking().CountAsync());
        }

        _output.WriteLine(
            $"Restart pass delivered {handled.Count} record(s) that were pending before the crash " +
            $"across {AggregateCount} aggregate(s); {deliveredBeforeCrash.Count} already-delivered " +
            "record(s) were not redelivered.");
    }

    /// <summary>
    /// Always-running diagnostic recording whether the container-backed assertions above actually
    /// executed, so a green suite is never mistaken for full coverage.
    /// </summary>
    [Fact]
    public void ContainerAvailability_IsReported()
    {
        _output.WriteLine(_postgres.Available
            ? "PostgreSQL container available - outbox restart assertions executed against a real database."
            : $"PostgreSQL container NOT available - outbox restart assertions were skipped. {SkipMessage}");

        // The fixture must always reach a decided state: either running, or skipped with a reason.
        Assert.True(_postgres.Available || _postgres.SkipReason is not null);
    }

    // ---------------------------------------------------------------------------------------
    // Phases
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Process A: enqueues <see cref="MessagesPerAggregate"/> messages for each of
    /// <see cref="AggregateCount"/> aggregates through the real <see cref="OutboxWriter"/>, all
    /// inside one committed transaction alongside the accompanying state changes.
    /// </summary>
    private async Task<List<OutboxMessage>> EnqueueAsync()
    {
        var enqueued = new List<OutboxMessage>();

        await using var db = _postgres.CreateDbContext();
        var writer = new OutboxWriter(db);

        await using var transaction = await db.Database.BeginTransactionAsync();

        for (var a = 0; a < AggregateCount; a++)
        {
            var org = NewOrganization();
            db.Organizations.Add(org);

            for (var i = 0; i < MessagesPerAggregate; i++)
            {
                var message = OutboxMessage.For(
                    org.Id,
                    // Two event types so the restarted worker also has to route correctly.
                    i % 2 == 0 ? EventTypeRunApplied : EventTypeAuditEntry,
                    new { org = org.Id, index = i },
                    correlationId: $"restart-{org.Id:N}-{i}");

                writer.Enqueue(message);
                enqueued.Add(message);
            }
        }

        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return enqueued;
    }

    /// <summary>
    /// Process A makes partial progress and then "crashes": it claims a batch with the real drainer,
    /// delivers the first two claimed rows, leaves one still-pending row mid-backoff with an elapsed
    /// <c>next_retry_at</c>, and is then disposed with the remaining rows still pending. Nothing
    /// about that in-flight claim survives - only the committed table state does.
    /// </summary>
    private async Task<(HashSet<Guid> DeliveredBeforeCrash, Guid BackedOffId)> MakePartialProgressThenCrashAsync()
    {
        var deliveredBeforeCrash = new HashSet<Guid>();
        Guid backedOffId;

        var crashedDb = _postgres.CreateDbContext();
        try
        {
            var crashedDrainer = new OutboxDrainer(crashedDb);

            // The pre-crash process claims work and gets partway through it.
            var claimed = await crashedDrainer.ClaimPendingAsync(
                OutboxDrainBackgroundService.BatchSize, DateTime.UtcNow, CancellationToken.None);

            Assert.Equal(AggregateCount * MessagesPerAggregate, claimed.Count);

            foreach (var message in claimed.Take(2))
            {
                await crashedDrainer.MarkDeliveredAsync(message.Id, DateTime.UtcNow, CancellationToken.None);
                deliveredBeforeCrash.Add(message.Id);
            }

            // One record was mid-backoff when the process died. Its delay has since elapsed, so the
            // restarted worker must pick it up again.
            var backedOff = claimed.First(m => !deliveredBeforeCrash.Contains(m.Id));
            backedOffId = backedOff.Id;

            var tracked = await crashedDb.OutboxMessages.FirstAsync(m => m.Id == backedOffId);
            tracked.RetryCount = 2;
            tracked.LastError = "simulated transient failure before the crash";
            tracked.NextRetryAt = DateTime.UtcNow - TimeSpan.FromSeconds(30);
            await crashedDb.SaveChangesAsync();
        }
        finally
        {
            // The crash: the pre-crash context (and with it the claim, the drainer and the worker
            // instance) is gone, with messages still pending in the table.
            await crashedDb.DisposeAsync();
        }

        return (deliveredBeforeCrash, backedOffId);
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    private static OutboxDrainBackgroundService NewWorker() =>
        new(new UnusedScopeFactory(), NullLogger<OutboxDrainBackgroundService>.Instance);

    private async Task ResetOutboxTablesAsync()
    {
        await using var db = _postgres.CreateDbContext();
        await db.OutboxMessages.ExecuteDeleteAsync();
        await db.DeadLetterMessages.ExecuteDeleteAsync();
    }

    private async Task<Dictionary<Guid, MessageState>> ReadStateAsync(IEnumerable<Guid> ids)
    {
        var idList = ids.ToList();

        await using var db = _postgres.CreateDbContext();

        return await db.OutboxMessages
            .AsNoTracking()
            .Where(m => idList.Contains(m.Id))
            .Select(m => new MessageState(
                m.Id, m.AggregateId, m.Sequence, m.Status, m.RetryCount, m.NextRetryAt, m.DeliveredAt))
            .ToDictionaryAsync(m => m.Id);
    }

    private static Organization NewOrganization()
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;

        return new Organization
        {
            Id = id,
            Name = $"Outbox Restart {id:N}",
            Slug = $"outbox-restart-{id:N}",
            CreatedAt = now,
            UpdatedAt = now,
            Require2FA = false
        };
    }

    private sealed record MessageState(
        Guid Id,
        Guid AggregateId,
        long Sequence,
        string Status,
        int RetryCount,
        DateTime? NextRetryAt,
        DateTime? DeliveredAt);

    /// <summary>Records the ids the restarted worker delivered, in dispatch order.</summary>
    private sealed class RecordingHandler : IOutboxMessageHandler
    {
        private readonly List<Guid> _handled;

        public RecordingHandler(string eventType, List<Guid> handled)
        {
            EventType = eventType;
            _handled = handled;
        }

        public string EventType { get; }

        public Task HandleAsync(OutboxMessage message, CancellationToken ct)
        {
            _handled.Add(message.Id);
            return Task.CompletedTask;
        }
    }

    /// <summary>Never used: <c>DrainOnceAsync</c> receives its dependencies directly.</summary>
    private sealed class UnusedScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new NotSupportedException();
    }

    private string SkipMessage =>
        $"Skipped: {_postgres.SkipReason ?? "no PostgreSQL container is available."} " +
        $"Start Docker (and leave {PostgresContainerFixture.SkipVariable} unset) to exercise the " +
        "outbox restart-resumes-delivery assertions against a real database.";
}
