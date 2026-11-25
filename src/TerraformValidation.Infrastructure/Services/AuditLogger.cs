using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Central write path for platform audit entries. Every auditable platform event (user login,
/// run created/applied, variable changed, policy updated, workspace created/deleted, team
/// membership changed, ...) flows through <see cref="LogAsync"/>. Persisting the entry is the
/// source of truth; external delivery to the configured S3/CloudWatch/SIEM destinations is now
/// re-backed by the durable transactional outbox (Requirement 8.5).
///
/// <para>
/// <b>Why the outbox.</b> Export used to be enqueued inline as a best-effort side call, so an
/// export enqueue that failed (or a process that died between the audit insert and the enqueue)
/// silently lost the export. The entry is now written to the outbox as an
/// <c>audit.entry</c> event that is enlisted in the <em>same</em> EF Core change-tracker as the
/// audit row itself — and therefore in the same PostgreSQL transaction as the action being
/// audited when the caller runs inside one. The event exists if and only if that transaction
/// commits (Requirements 6.1, 6.2), and <c>AuditExportOutboxHandler</c> performs the delivery
/// with retry/backoff/dead-letter semantics.
/// </para>
///
/// <para>
/// Wiring the enqueue at this single point means every event logged through the platform is
/// exported without scattering export calls across individual event sites.
/// </para>
/// </summary>
public class AuditLogger : IAuditLogger
{
    /// <summary>
    /// Outbox <c>event_type</c> dispatch key for an audit entry awaiting external export.
    /// Shared with <see cref="AuditExportOutboxHandler.AuditEntryEventType"/>.
    /// </summary>
    public const string AuditEntryEventType = "audit.entry";

    private readonly IAuditRepository _repository;
    private readonly IOutboxWriter _outbox;
    private readonly ILogger<AuditLogger> _logger;

    public AuditLogger(
        IAuditRepository repository,
        IOutboxWriter outbox,
        ILogger<AuditLogger> logger)
    {
        _repository = repository;
        _outbox = outbox;
        _logger = logger;
    }

    public async Task LogAsync(AuditEntry entry, CancellationToken ct = default)
    {
        if (entry.Id == Guid.Empty)
            entry.Id = Guid.NewGuid();

        if (entry.Timestamp == default)
            entry.Timestamp = DateTime.UtcNow;

        // Enqueue BEFORE persisting: the outbox writer only enlists the row in the shared scoped
        // PlatformDbContext, so the SaveChanges performed by the repository below flushes the audit
        // row and the audit.entry event together. If the caller holds an ambient transaction for the
        // action being audited, both land in that transaction and are absent entirely when it rolls
        // back (Requirements 6.1, 6.2, 8.5).
        EnqueueExportEvent(entry);

        await _repository.AddAsync(entry, ct);
    }

    public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default)
    {
        return _repository.QueryAsync(filters, ct);
    }

    /// <summary>
    /// Enlists the <c>audit.entry</c> export event in the current change-tracker.
    ///
    /// <para>
    /// The payload is the audit entry itself, serialized exactly as the export destination handlers
    /// serialize it, so the delivered bytes are identical to those the legacy batch path produced
    /// (Requirement 8.5). The organization id is the aggregate (ordering) key so an organization's
    /// entries are delivered in the order they were written (Requirement 7.2); entries with no
    /// organization fall back to their own id, which keeps the key well defined — the handler
    /// no-ops on them because there are no org-scoped destinations to route them to.
    /// </para>
    ///
    /// <para>
    /// Enqueue failures must never fail the primary audit write for the caller, so they are logged
    /// and swallowed; the audit row is still persisted by the caller's <c>SaveChanges</c>.
    /// </para>
    /// </summary>
    private void EnqueueExportEvent(AuditEntry entry)
    {
        try
        {
            _outbox.Enqueue(OutboxMessage.For(
                aggregateId: entry.OrganizationId ?? entry.Id,
                eventType: AuditEntryEventType,
                payload: entry,
                // The writer falls back to the ambient correlation/trace context when these are null.
                correlationId: entry.CorrelationId is { } id && id != Guid.Empty ? id.ToString() : null,
                traceContext: null));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enqueue audit entry {AuditEntryId} for external export", entry.Id);
        }
    }
}
