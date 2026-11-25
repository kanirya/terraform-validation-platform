using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="OutboxDrainer"/>: the claim query's per-aggregate ordering and
/// backoff-awareness (Requirements 6.4, 7.2), the delivered transition (Requirement 7.3), and the
/// exponential-backoff / dead-letter transitions (Requirements 8.1, 8.2, 8.3).
/// </summary>
public class OutboxDrainerTests
{
    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"outbox-drain-{Guid.NewGuid():N}")
            .Options);

    private static OutboxMessage Pending(Guid aggregateId, long sequence, DateTime? nextRetryAt = null)
    {
        var message = OutboxMessage.For(aggregateId, "run.applied", new { seq = sequence });
        message.Sequence = sequence;
        message.NextRetryAt = nextRetryAt;
        return message;
    }

    [Fact]
    public async Task ClaimPendingAsync_ReturnsMessagesOrderedByAggregateThenSequence()
    {
        var now = new DateTime(2026, 3, 7, 9, 0, 0, DateTimeKind.Utc);
        var aggA = new Guid("11111111-1111-1111-1111-111111111111");
        var aggB = new Guid("22222222-2222-2222-2222-222222222222");

        await using var db = NewDb();
        db.OutboxMessages.AddRange(
            Pending(aggB, 4),
            Pending(aggA, 3),
            Pending(aggB, 2),
            Pending(aggA, 1));
        await db.SaveChangesAsync();

        var claimed = await new OutboxDrainer(db).ClaimPendingAsync(10, now, CancellationToken.None);

        Assert.Equal(
            new[] { (aggA, 1L), (aggA, 3L), (aggB, 2L), (aggB, 4L) },
            claimed.Select(m => (m.AggregateId, m.Sequence)).ToArray());
    }

    [Fact]
    public async Task ClaimPendingAsync_SkipsDeliveredAndNotYetDueMessagesAndHonorsBatchSize()
    {
        var now = new DateTime(2026, 3, 7, 9, 0, 0, DateTimeKind.Utc);
        var agg = Guid.NewGuid();

        await using var db = NewDb();
        var due = Pending(agg, 1, now.AddSeconds(-1));
        var dueNow = Pending(agg, 2, now);
        var notYetDue = Pending(agg, 3, now.AddSeconds(5));
        var delivered = Pending(agg, 4);
        delivered.Status = OutboxMessage.StatusDelivered;
        delivered.DeliveredAt = now;

        db.OutboxMessages.AddRange(due, dueNow, notYetDue, delivered);
        await db.SaveChangesAsync();

        var drainer = new OutboxDrainer(db);

        var claimed = await drainer.ClaimPendingAsync(10, now, CancellationToken.None);
        Assert.Equal(new[] { due.Id, dueNow.Id }, claimed.Select(m => m.Id).ToArray());

        var bounded = await drainer.ClaimPendingAsync(1, now, CancellationToken.None);
        Assert.Equal(new[] { due.Id }, bounded.Select(m => m.Id).ToArray());

        Assert.Empty(await drainer.ClaimPendingAsync(0, now, CancellationToken.None));
    }

    [Fact]
    public async Task MarkDeliveredAsync_MakesTheMessageTerminalAndUnclaimable()
    {
        var now = new DateTime(2026, 3, 7, 9, 0, 0, DateTimeKind.Utc);
        var message = Pending(Guid.NewGuid(), 1);

        await using var db = NewDb();
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();

        var drainer = new OutboxDrainer(db);
        await drainer.MarkDeliveredAsync(message.Id, now, CancellationToken.None);

        var stored = await db.OutboxMessages.SingleAsync(m => m.Id == message.Id);
        Assert.Equal(OutboxMessage.StatusDelivered, stored.Status);
        Assert.Equal(now, stored.DeliveredAt);
        Assert.Null(stored.NextRetryAt);
        Assert.Empty(await drainer.ClaimPendingAsync(10, now, CancellationToken.None));
    }

    [Fact]
    public async Task ApplyFailureAsync_SchedulesExponentialBackoffWhileRetriesRemain()
    {
        var now = new DateTime(2026, 3, 7, 9, 0, 0, DateTimeKind.Utc);
        var message = Pending(Guid.NewGuid(), 1);

        await using var db = NewDb();
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();

        var drainer = new OutboxDrainer(db);
        int[] expectedBackoffSeconds = [1, 2, 4, 8, 16];

        for (var i = 0; i < expectedBackoffSeconds.Length; i++)
        {
            var deadLettered = await drainer.ApplyFailureAsync(message.Id, "boom", now, CancellationToken.None);

            Assert.False(deadLettered);
            var stored = await db.OutboxMessages.SingleAsync(m => m.Id == message.Id);
            Assert.Equal(OutboxMessage.StatusPending, stored.Status);
            Assert.Equal(i + 1, stored.RetryCount);
            Assert.Equal("boom", stored.LastError);
            Assert.Equal(now.AddSeconds(expectedBackoffSeconds[i]), stored.NextRetryAt);
        }

        Assert.Empty(db.DeadLetterMessages);
    }

    [Fact]
    public async Task ApplyFailureAsync_MovesMessageToDeadLetterStoreOnceBudgetIsExhausted()
    {
        var now = new DateTime(2026, 3, 7, 9, 0, 0, DateTimeKind.Utc);
        var message = Pending(Guid.NewGuid(), 7);

        await using var db = NewDb();
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();

        var drainer = new OutboxDrainer(db);
        var deadLettered = false;
        for (var attempt = 0; attempt <= AuditExportBackgroundService.MaxRetries; attempt++)
        {
            deadLettered = await drainer.ApplyFailureAsync(message.Id, "boom", now, CancellationToken.None);
        }

        Assert.True(deadLettered);
        Assert.Empty(db.OutboxMessages);

        var dead = await db.DeadLetterMessages.SingleAsync();
        Assert.Equal(message.Id, dead.Id);
        Assert.Equal(message.AggregateId, dead.AggregateId);
        Assert.Equal(message.EventType, dead.EventType);
        Assert.Equal("boom", dead.LastError);
        Assert.Equal(AuditExportBackgroundService.MaxRetries + 1, dead.RetryCount);
        Assert.Equal(now, dead.DeadLetteredAt);
    }

    [Fact]
    public async Task ApplyFailureAsync_RecordsAReasonEvenWhenTheFailureHasNoMessage()
    {
        var now = new DateTime(2026, 3, 7, 9, 0, 0, DateTimeKind.Utc);
        var message = Pending(Guid.NewGuid(), 1);

        await using var db = NewDb();
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();

        var drainer = new OutboxDrainer(db);
        for (var attempt = 0; attempt <= AuditExportBackgroundService.MaxRetries; attempt++)
        {
            await drainer.ApplyFailureAsync(message.Id, null, now, CancellationToken.None);
        }

        var dead = await db.DeadLetterMessages.SingleAsync();
        Assert.False(string.IsNullOrWhiteSpace(dead.LastError));
    }

    [Fact]
    public async Task UnknownMessageIdsAreNoOps()
    {
        var now = DateTime.UtcNow;
        await using var db = NewDb();
        var drainer = new OutboxDrainer(db);

        await drainer.MarkDeliveredAsync(Guid.NewGuid(), now, CancellationToken.None);

        Assert.False(await drainer.ApplyFailureAsync(Guid.NewGuid(), "boom", now, CancellationToken.None));
        Assert.Empty(db.DeadLetterMessages);
    }
}
