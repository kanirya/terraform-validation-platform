namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A dead-lettered outbox record. When an <see cref="OutboxMessage"/> exhausts its retry budget
/// (<c>RetryCount &gt; MaxRetries</c>), the drain worker moves it here with the last failure reason
/// recorded so it can be inspected and, if needed, replayed (Requirements 8.3, 8.4).
/// </summary>
public class DeadLetterMessage
{
    /// <summary>Original outbox id (stable event id).</summary>
    public Guid Id { get; set; }

    /// <summary>Ordering key carried over from the originating outbox message.</summary>
    public Guid AggregateId { get; set; }

    /// <summary>Dispatch key carried over from the originating outbox message.</summary>
    public string EventType { get; set; } = null!;

    /// <summary>Serialized (JSON) event payload persisted to the <c>jsonb</c> column.</summary>
    public string Payload { get; set; } = null!;

    /// <summary>Originating correlation id, preserved for diagnostics.</summary>
    public string? CorrelationId { get; set; }

    /// <summary>Number of delivery attempts that failed before dead-lettering.</summary>
    public int RetryCount { get; set; }

    /// <summary>The last failure reason recorded before dead-lettering.</summary>
    public string LastError { get; set; } = null!;

    /// <summary>When the original message was enqueued.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When the message was moved to the dead-letter store.</summary>
    public DateTime DeadLetteredAt { get; set; }

    /// <summary>
    /// Creates a dead-letter record from an outbox message that has exhausted its retry budget.
    /// </summary>
    public static DeadLetterMessage From(OutboxMessage message, string lastError)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(lastError);

        return new DeadLetterMessage
        {
            Id = message.Id,
            AggregateId = message.AggregateId,
            EventType = message.EventType,
            Payload = message.Payload,
            CorrelationId = message.CorrelationId,
            RetryCount = message.RetryCount,
            LastError = lastError,
            CreatedAt = message.CreatedAt,
            DeadLetteredAt = DateTime.UtcNow,
        };
    }
}
