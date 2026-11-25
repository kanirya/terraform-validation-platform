using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Outbox consumer that delivers an audit entry to every active export destination configured for
/// the entry's organization. This is the outbox-backed replacement for the audit-export batch
/// pipeline: the delivery itself is performed by the existing
/// <see cref="IExportDestinationHandler"/> implementations (S3, CloudWatch, SIEM), so the external
/// behavior — object keys, log stream names, NDJSON/JSON/CEF payloads, auth headers — is unchanged
/// (Requirement 8.5). What improves is durability: the event is written in the same transaction as
/// the audited action and is retried with backoff / dead-lettered by the outbox drain worker
/// instead of being a best-effort side call.
///
/// <para>
/// <b>Idempotency.</b> Outbox delivery is at-least-once, so the handler claims each
/// (event, destination) pair in the <see cref="IProcessedEventStore"/> ledger before delivering.
/// A redelivery of an already-delivered pair loses the claim and is skipped, so the entry is never
/// pushed to the same destination twice (Requirement 7.1). The claim is per destination, so a
/// partially successful fan-out (S3 delivered, CloudWatch failed) only re-delivers the destination
/// that failed; the claim for a failed delivery is released so the retry can re-attempt it.
/// </para>
///
/// <para>
/// <b>Tenant context.</b> <c>export_destinations</c> is organization-scoped and protected by RLS.
/// The drain worker has no request and therefore no org claim, so the destination lookup runs
/// inside an explicit <see cref="OrgContextScope"/> for the entry's organization
/// (Requirement 10.3).
/// </para>
/// </summary>
public sealed class AuditExportOutboxHandler : IOutboxMessageHandler
{
    /// <summary>Outbox <c>event_type</c> dispatch key this handler consumes.</summary>
    public const string AuditEntryEventType = AuditLogger.AuditEntryEventType;

    /// <summary>Ledger consumer prefix; the destination id is appended to scope claims per destination.</summary>
    public const string ConsumerName = "audit-export-outbox";

    private readonly IExportDestinationRepository _destinations;
    private readonly IEnumerable<IExportDestinationHandler> _handlers;
    private readonly IProcessedEventStore _processed;
    private readonly ILogger<AuditExportOutboxHandler> _logger;

    public AuditExportOutboxHandler(
        IExportDestinationRepository destinations,
        IEnumerable<IExportDestinationHandler> handlers,
        IProcessedEventStore processed,
        ILogger<AuditExportOutboxHandler> logger)
    {
        _destinations = destinations;
        _handlers = handlers;
        _processed = processed;
        _logger = logger;
    }

    /// <inheritdoc />
    public string EventType => AuditEntryEventType;

    /// <summary>
    /// Builds the per-destination ledger consumer key. Claims are scoped to the destination so each
    /// destination in an organization's fan-out is deduplicated independently.
    /// </summary>
    public static string ConsumerFor(Guid destinationId) => $"{ConsumerName}:{destinationId}";

    /// <summary>
    /// Deserializes the <c>audit.entry</c> payload written by <see cref="AuditLogger"/>. Throws
    /// when the payload is not a usable audit entry so the drain worker backs the message off and
    /// eventually dead-letters it rather than silently dropping an audit event.
    /// </summary>
    public static AuditEntry DeserializePayload(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new InvalidOperationException("audit.entry outbox message carries an empty payload.");
        }

        var entry = JsonSerializer.Deserialize<AuditEntry>(payload)
            ?? throw new InvalidOperationException("audit.entry outbox payload deserialized to null.");

        return entry;
    }

    /// <summary>
    /// Projects the event onto the single-entry batch descriptor the existing destination handlers
    /// expect. The batch is never persisted — it only carries the identity and timestamp the
    /// handlers use to build S3 object keys and CloudWatch log stream names. Both are derived from
    /// the outbox message, which is stable across delivery attempts (Requirement 6.5), so a retry
    /// targets the same key/stream instead of creating a duplicate object.
    /// </summary>
    public static AuditExportBatch BuildBatch(OutboxMessage message, Guid destinationId) => new()
    {
        Id = message.Id,
        DestinationId = destinationId,
        Status = "pending",
        EventCount = 1,
        RetryCount = message.RetryCount,
        CreatedAt = message.CreatedAt == default ? DateTime.UtcNow : message.CreatedAt
    };

    /// <inheritdoc />
    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);

        var entry = DeserializePayload(message.Payload);

        // Entries with no organization cannot be routed to org-scoped destinations — the same gate
        // the batch-based exporter applied. Nothing to deliver, so the message is complete.
        if (entry.OrganizationId is not { } orgId || orgId == Guid.Empty)
        {
            return;
        }

        List<Exception>? failures = null;

        using (OrgContextScope.For(orgId))
        {
            var destinations = await _destinations.GetByOrgAsync(orgId, ct);

            foreach (var destination in destinations.Where(d => d.IsActive))
            {
                ct.ThrowIfCancellationRequested();

                var handler = _handlers.FirstOrDefault(h => h.DestinationType == destination.DestinationType);
                if (handler is null)
                {
                    _logger.LogWarning(
                        "No export destination handler registered for type {DestinationType}; skipping destination {DestinationId}",
                        destination.DestinationType, destination.Id);
                    continue;
                }

                var consumer = ConsumerFor(destination.Id);

                // At-least-once redelivery must not push the same entry to the same destination
                // twice (Requirement 7.1).
                if (!await _processed.TryMarkProcessedAsync(message.Id, consumer, ct))
                {
                    _logger.LogDebug(
                        "Audit entry {AuditEntryId} was already delivered to destination {DestinationId}; skipping duplicate",
                        entry.Id, destination.Id);
                    continue;
                }

                try
                {
                    await handler.DeliverBatchAsync(destination, BuildBatch(message, destination.Id), new[] { entry }, ct);
                }
                catch (Exception ex)
                {
                    // Release the claim so the outbox retry re-attempts this destination; destinations
                    // that already succeeded keep their claim and are not delivered again.
                    await ReleaseClaimAsync(message.Id, consumer, ct);

                    _logger.LogError(ex,
                        "Audit entry {AuditEntryId} delivery to destination {DestinationId} ({DestinationType}) failed",
                        entry.Id, destination.Id, destination.DestinationType);

                    (failures ??= new List<Exception>()).Add(ex);
                }
            }
        }

        // Surface failures to the drain worker so it applies the standard backoff / dead-letter
        // policy for this message (Requirements 8.1, 8.2, 8.3).
        if (failures is { Count: > 0 })
        {
            throw failures.Count == 1
                ? failures[0]
                : new AggregateException(
                    $"Audit entry export failed for {failures.Count} destinations.", failures);
        }
    }

    private async Task ReleaseClaimAsync(Guid eventId, string consumer, CancellationToken ct)
    {
        try
        {
            await _processed.ReleaseAsync(eventId, consumer, ct);
        }
        catch (Exception ex)
        {
            // The claim stays in place: the retry will skip this destination rather than risk a
            // duplicate delivery. Log loudly so the stuck destination is visible.
            _logger.LogError(ex,
                "Failed to release idempotency claim for event {EventId} / consumer {Consumer}; the retry will skip this destination",
                eventId, consumer);
        }
    }
}
