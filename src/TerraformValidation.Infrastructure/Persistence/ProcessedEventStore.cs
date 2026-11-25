using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL-backed idempotency ledger over <c>processed_events</c>. Because outbox delivery is
/// at-least-once, consumers call <see cref="TryMarkProcessedAsync"/> before doing work: the first
/// caller for a given (event, consumer) pair wins and gets <c>true</c>; every redelivery gets
/// <c>false</c> and no-ops, so the end state stays idempotent (Requirement 7.1).
/// </summary>
/// <remarks>
/// The claim is a single atomic statement (<c>INSERT ... ON CONFLICT DO NOTHING</c>) rather than a
/// read-then-write, so two concurrent workers racing on the same event cannot both observe "not yet
/// processed" — the loser's insert affects zero rows. When the ledger insert runs inside the
/// consumer's ambient transaction it commits or rolls back together with the consumer's own writes.
/// </remarks>
public sealed class ProcessedEventStore : IProcessedEventStore
{
    private readonly PlatformDbContext _db;

    public ProcessedEventStore(PlatformDbContext db) => _db = db;

    /// <inheritdoc />
    public async Task<bool> TryMarkProcessedAsync(Guid eventId, string consumer, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);

        var processedAt = DateTime.UtcNow;

        // Relational providers get the race-free single-statement claim.
        if (_db.Database.IsRelational())
        {
            var inserted = await _db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 INSERT INTO processed_events (event_id, consumer, processed_at)
                 VALUES ({eventId}, {consumer}, {processedAt})
                 ON CONFLICT (event_id, consumer) DO NOTHING
                 """,
                ct);

            return inserted == 1;
        }

        // Non-relational providers (in-memory test doubles) have no upsert grammar: fall back to a
        // check-then-insert and still treat a key collision on write as "already processed".
        var existing = await _db.ProcessedEvents
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.EventId == eventId && e.Consumer == consumer, ct);

        if (existing is not null)
        {
            return false;
        }

        var entry = _db.ProcessedEvents.Add(ProcessedEvent.For(eventId, consumer));

        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Another writer inserted the same pair first; drop our copy so the context stays usable.
            entry.State = EntityState.Detached;
            return false;
        }
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(Guid eventId, string consumer, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);

        if (_db.Database.IsRelational())
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 DELETE FROM processed_events
                 WHERE event_id = {eventId} AND consumer = {consumer}
                 """,
                ct);
            return;
        }

        // Non-relational providers (in-memory test doubles): tracked delete.
        var existing = await _db.ProcessedEvents
            .FirstOrDefaultAsync(e => e.EventId == eventId && e.Consumer == consumer, ct);

        if (existing is null)
        {
            return;
        }

        _db.ProcessedEvents.Remove(existing);
        await _db.SaveChangesAsync(ct);
    }
}
