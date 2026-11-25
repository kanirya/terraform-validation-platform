using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Infrastructure.Persistence;

/// <summary>
/// EF Core backed <see cref="IOutboxDrainer"/> over <c>outbox_messages</c> / <c>dead_letter_messages</c>.
///
/// <para>
/// Claiming reads pending rows that are due (no <see cref="OutboxMessage.NextRetryAt"/>, or the
/// scheduled time has elapsed) ordered by <c>(aggregate_id, sequence)</c>, which is exactly the
/// order supported by the <c>ix_outbox_pending</c> index and guarantees that messages for a single
/// aggregate are handed to the worker in ascending persisted sequence (Requirements 6.4, 7.2).
/// </para>
///
/// <para>
/// Failure handling reuses the audit exporter's semantics verbatim
/// (<see cref="AuditExportBackgroundService.CalculateRetryDelay"/>,
/// <see cref="AuditExportBackgroundService.MaxRetries"/>): retry <c>N</c> is deferred by
/// <c>2^(N-1)</c> seconds (1s, 2s, 4s, 8s, 16s) and once <c>RetryCount &gt; MaxRetries</c> the row
/// is moved to the dead-letter store with the last failure reason (Requirements 8.1, 8.2, 8.3).
/// </para>
/// </summary>
public sealed class OutboxDrainer : IOutboxDrainer
{
    /// <summary>Recorded as the dead-letter reason when a failure arrives without a message.</summary>
    internal const string UnknownError = "Delivery failed without an error message.";

    private readonly PlatformDbContext _db;

    public OutboxDrainer(PlatformDbContext db) => _db = db;

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxMessage>> ClaimPendingAsync(int batchSize, DateTime now, CancellationToken ct)
    {
        if (batchSize <= 0) return Array.Empty<OutboxMessage>();

        return await _db.OutboxMessages
            .Where(m => m.Status == OutboxMessage.StatusPending
                        && (m.NextRetryAt == null || m.NextRetryAt <= now))
            .OrderBy(m => m.AggregateId)
            .ThenBy(m => m.Sequence)
            .Take(batchSize)
            .ToListAsync(ct);
    }

    /// <inheritdoc />
    public async Task MarkDeliveredAsync(Guid outboxId, DateTime now, CancellationToken ct)
    {
        var message = await _db.OutboxMessages.FirstOrDefaultAsync(m => m.Id == outboxId, ct);
        if (message is null) return;

        // Terminal success state: the row is no longer selected by the claim query, so normal
        // operation never redelivers it (Requirement 7.3).
        message.Status = OutboxMessage.StatusDelivered;
        message.DeliveredAt = now;
        message.NextRetryAt = null;

        await _db.SaveChangesAsync(ct);
    }

    /// <inheritdoc />
    public async Task<bool> ApplyFailureAsync(Guid outboxId, string? error, DateTime now, CancellationToken ct)
    {
        var message = await _db.OutboxMessages.FirstOrDefaultAsync(m => m.Id == outboxId, ct);
        if (message is null) return false;

        message.RetryCount++;
        message.LastError = error;

        if (message.RetryCount > AuditExportBackgroundService.MaxRetries)
        {
            // Retry budget exhausted: move the record to the dead-letter store, preserving the
            // stable event id and the last failure reason (Requirement 8.3).
            var deadLetter = DeadLetterMessage.From(
                message,
                string.IsNullOrWhiteSpace(error) ? UnknownError : error);
            deadLetter.DeadLetteredAt = now;

            _db.DeadLetterMessages.Add(deadLetter);
            _db.OutboxMessages.Remove(message);

            await _db.SaveChangesAsync(ct);
            return true;
        }

        // Retries remaining: keep the message pending and defer the next attempt by the
        // exponential backoff delay for this retry number (Requirements 8.1, 8.2).
        message.Status = OutboxMessage.StatusPending;
        message.NextRetryAt = now + AuditExportBackgroundService.CalculateRetryDelay(message.RetryCount);

        await _db.SaveChangesAsync(ct);
        return false;
    }
}
