using System.Text.Json;

namespace TerraformValidation.Domain.Entities;

/// <summary>
/// A durable transactional-outbox record. An outbox row is written in the same EF Core
/// transaction as the state change it accompanies, and is later claimed, delivered, retried
/// (with exponential backoff) and, if the retry budget is exhausted, dead-lettered by the
/// outbox drain worker (Requirements 6, 7, 8).
///
/// <para>
/// <see cref="Id"/> is a stable event identifier that remains constant across delivery
/// attempts so consumers can deduplicate (at-least-once delivery with an idempotent
/// end-state, Requirement 6.5). <see cref="AggregateId"/> combined with <see cref="Sequence"/>
/// defines per-aggregate ordering (Requirement 7.2); <see cref="Sequence"/> is assigned by the
/// database identity column.
/// </para>
/// </summary>
public class OutboxMessage
{
    /// <summary>Stable event id, constant across all delivery attempts (Requirement 6.5).</summary>
    public Guid Id { get; set; }

    /// <summary>Ordering key: messages for the same aggregate are delivered in sequence order (Requirement 7.2).</summary>
    public Guid AggregateId { get; set; }

    /// <summary>Monotonic persisted order, assigned by the database identity column.</summary>
    public long Sequence { get; set; }

    /// <summary>Dispatch key used to route the message to an <c>IOutboxMessageHandler</c>.</summary>
    public string EventType { get; set; } = null!;

    /// <summary>Serialized (JSON) event payload persisted to the <c>jsonb</c> column.</summary>
    public string Payload { get; set; } = null!;

    /// <summary>Originating correlation id, carried through to consumer logs (Requirement 3.4).</summary>
    public string? CorrelationId { get; set; }

    /// <summary>W3C <c>traceparent</c> for linking the drain span back to the originating trace.</summary>
    public string? TraceContext { get; set; }

    /// <summary>Delivery status: <see cref="StatusPending"/> or <see cref="StatusDelivered"/>.</summary>
    public string Status { get; set; } = StatusPending;

    /// <summary>Number of delivery attempts that have failed so far.</summary>
    public int RetryCount { get; set; }

    /// <summary>Earliest time the message may be retried, per the backoff schedule (Requirements 8.1, 8.2).</summary>
    public DateTime? NextRetryAt { get; set; }

    /// <summary>The last failure reason recorded for this message.</summary>
    public string? LastError { get; set; }

    /// <summary>When the message was enqueued.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When the message was successfully delivered, if it has been.</summary>
    public DateTime? DeliveredAt { get; set; }

    public const string StatusPending = "pending";
    public const string StatusDelivered = "delivered";

    /// <summary>
    /// Creates a new pending outbox message for the given aggregate. The payload is serialized
    /// to JSON for the <c>jsonb</c> column. <see cref="Sequence"/> is intentionally left unset
    /// (0) so the database identity column assigns the monotonic order on insert.
    /// </summary>
    public static OutboxMessage For(
        Guid aggregateId,
        string eventType,
        object payload,
        string? correlationId = null,
        string? traceContext = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentNullException.ThrowIfNull(payload);

        var payloadJson = payload as string ?? JsonSerializer.Serialize(payload);

        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            AggregateId = aggregateId,
            EventType = eventType,
            Payload = payloadJson,
            CorrelationId = correlationId,
            TraceContext = traceContext,
            Status = StatusPending,
            RetryCount = 0,
            NextRetryAt = null,
            LastError = null,
            CreatedAt = DateTime.UtcNow,
            DeliveredAt = null,
        };
    }
}
