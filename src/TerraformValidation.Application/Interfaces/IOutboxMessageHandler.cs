using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Handles a delivered outbox message for a specific <see cref="EventType"/>. The drain worker
/// dispatches each claimed message to the handler whose <see cref="EventType"/> matches, and
/// handlers are expected to be idempotent (Requirements 6.3, 6.4).
/// </summary>
public interface IOutboxMessageHandler
{
    /// <summary>The event-type dispatch key this handler is responsible for.</summary>
    string EventType { get; }

    /// <summary>Delivers the message to its downstream destination.</summary>
    Task HandleAsync(OutboxMessage message, CancellationToken ct);
}
