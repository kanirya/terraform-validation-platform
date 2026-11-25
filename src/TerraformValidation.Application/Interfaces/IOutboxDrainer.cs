using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Drains the transactional outbox: claims pending messages in per-aggregate order, marks them
/// delivered, and applies exponential backoff or dead-letters them when the retry budget is
/// exhausted (Requirements 6.4, 7.2, 7.3, 8.1, 8.2, 8.3).
/// </summary>
public interface IOutboxDrainer
{
    /// <summary>
    /// Claims a bounded batch of pending messages, ordered by <c>(aggregate_id, sequence)</c>,
    /// respecting per-aggregate ordering and <c>NextRetryAt</c> scheduling.
    /// </summary>
    Task<IReadOnlyList<OutboxMessage>> ClaimPendingAsync(int batchSize, DateTime now, CancellationToken ct);

    /// <summary>Marks a claimed message as successfully delivered.</summary>
    Task MarkDeliveredAsync(Guid outboxId, DateTime now, CancellationToken ct);

    /// <summary>
    /// Applies exponential backoff or moves the message to dead-letter when the retry budget is
    /// exhausted. Returns <c>true</c> when the message was dead-lettered, <c>false</c> when it was
    /// rescheduled for retry.
    /// </summary>
    Task<bool> ApplyFailureAsync(Guid outboxId, string? error, DateTime now, CancellationToken ct);
}
