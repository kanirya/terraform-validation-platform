namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Idempotency ledger for at-least-once delivery. Consumers record processed event ids so a
/// redelivered event is recognized and skipped, yielding an idempotent end-state (Requirement 7.1).
/// </summary>
public interface IProcessedEventStore
{
    /// <summary>
    /// Records that <paramref name="eventId"/> was processed by <paramref name="consumer"/>.
    /// Returns <c>true</c> when this is the first time the pair is seen, or <c>false</c> when it
    /// was already processed (the caller should then no-op).
    /// </summary>
    Task<bool> TryMarkProcessedAsync(Guid eventId, string consumer, CancellationToken ct);

    /// <summary>
    /// Releases a claim previously taken by <see cref="TryMarkProcessedAsync"/> because the work it
    /// guarded did not complete. Without this, a consumer that claims an event and then fails would
    /// no-op on every redelivery, turning a retryable failure into a silent drop. Releasing is a
    /// no-op when no claim is held.
    /// </summary>
    Task ReleaseAsync(Guid eventId, string consumer, CancellationToken ct);
}
