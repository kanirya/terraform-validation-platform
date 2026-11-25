namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Idempotency-ledger entry recording that a specific consumer has processed a specific event.
/// Consumers check-and-insert against this ledger so at-least-once delivery yields an idempotent
/// end state: a duplicate delivery finds an existing (<see cref="EventId"/>, <see cref="Consumer"/>)
/// row and no-ops (Requirement 7.1).
/// </summary>
public class ProcessedEvent
{
    /// <summary>The stable outbox event id that was processed.</summary>
    public Guid EventId { get; set; }

    /// <summary>The logical consumer that processed the event; part of the composite primary key.</summary>
    public string Consumer { get; set; } = null!;

    /// <summary>When the event was marked processed by the consumer.</summary>
    public DateTime ProcessedAt { get; set; }

    /// <summary>Creates a processed-event ledger entry for the given event and consumer.</summary>
    public static ProcessedEvent For(Guid eventId, string consumer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);

        return new ProcessedEvent
        {
            EventId = eventId,
            Consumer = consumer,
            ProcessedAt = DateTime.UtcNow,
        };
    }
}
