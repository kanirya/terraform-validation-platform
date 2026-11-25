using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Services;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Studio-facing audit writer (Requirement 25.3). Translates a <see cref="StudioAuditAction"/> plus
/// its <see cref="StudioAuditContext"/> into a platform <see cref="AuditEntry"/> and persists it
/// through the shared <see cref="IAuditLogger"/>, so Studio audit events are exported through the
/// same durable outbox path as every other platform audit event.
///
/// <para>
/// The entry always carries the five fields Requirement 25.3 mandates: actor (<see cref="AuditEntry.UserId"/>),
/// action (<see cref="AuditEntry.Operation"/>), target (<see cref="AuditEntry.ResourceType"/> +
/// <see cref="AuditEntry.ResourceId"/>), organization (<see cref="AuditEntry.OrganizationId"/>), and
/// timestamp (stamped here). Detail payloads are scrubbed of secret/credential values before
/// persistence (Requirement 25.4) via <see cref="StudioSecretScrubber"/>.
/// </para>
///
/// <para>
/// Auditing must never fail the action being audited: any failure of the underlying logger is
/// logged and swallowed.
/// </para>
/// </summary>
public sealed class StudioAuditWriter : IStudioAuditWriter
{
    private const string OperationPrefix = "Studio";
    private const string DefaultOutcome = "success";

    private readonly IAuditLogger _auditLogger;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<StudioAuditWriter> _logger;

    public StudioAuditWriter(
        IAuditLogger auditLogger,
        ILogger<StudioAuditWriter> logger,
        TimeProvider? timeProvider = null)
    {
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task RecordAsync(StudioAuditAction action, StudioAuditContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context, nameof(context));

        try
        {
            var entry = new AuditEntry
            {
                Id = Guid.NewGuid(),
                Timestamp = _timeProvider.GetUtcNow().UtcDateTime,
                OrganizationId = context.OrganizationId,
                UserId = context.Actor,
                ActorEmail = context.ActorEmail,
                Operation = OperationName(context.TargetType, action),
                ResourceType = context.TargetType,
                ResourceId = context.TargetId,
                Outcome = string.IsNullOrWhiteSpace(context.Outcome) ? DefaultOutcome : context.Outcome,
                CorrelationId = context.CorrelationId,
                IpAddress = context.IpAddress,
                // Requirement 25.4: never persist secret/credential values in the audit payload.
                Details = StudioSecretScrubber.ScrubDetails(context.Details),
            };

            await _auditLogger.LogAsync(entry, ct);
        }
        catch (Exception ex)
        {
            // Auditing must never fail the primary operation (parity with AuditLogger/ComponentLibraryService).
            _logger.LogWarning(ex, "Failed to write Studio audit entry for {Action} on {TargetType} {TargetId}",
                action, context.TargetType, context.TargetId);
        }
    }

    /// <summary>
    /// Builds the canonical operation string, e.g. <c>Studio.InfraDesign.Create</c>. A well-known
    /// operation name keeps audit queries and export routing consistent with the rest of the
    /// platform's dotted operation convention.
    /// </summary>
    private static string OperationName(string targetType, StudioAuditAction action)
    {
        var target = string.IsNullOrWhiteSpace(targetType) ? "Unknown" : targetType.Trim();
        return $"{OperationPrefix}.{target}.{action}";
    }
}
