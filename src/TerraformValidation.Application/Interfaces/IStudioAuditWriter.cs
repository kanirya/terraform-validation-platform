namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// The mutating Studio actions that require an audit entry (Requirement 25.3): create, update,
/// delete, share, export, and plugin management.
/// </summary>
public enum StudioAuditAction
{
    Create,
    Update,
    Delete,
    Share,
    Export,
    Plugin,
}

/// <summary>
/// The actor/target context recorded alongside a Studio audit action. Every field required by
/// Requirement 25.3 (actor, action, target, organization, timestamp) is captured: the action is
/// the <see cref="StudioAuditAction"/> passed with this context, the timestamp is stamped by the
/// audit writer, and the remaining fields live here. <see cref="Details"/> is scrubbed of secret
/// values before the entry is written.
/// </summary>
public sealed record StudioAuditContext
{
    /// <summary>Organization that owns the target (Requirement 25.3).</summary>
    public required Guid OrganizationId { get; init; }

    /// <summary>Identifier of the acting user (Requirement 25.3).</summary>
    public required string Actor { get; init; }

    /// <summary>Optional email of the acting user, recorded when known.</summary>
    public string? ActorEmail { get; init; }

    /// <summary>Kind of target acted on, e.g. <c>InfraDesign</c>, <c>ShareLink</c>, <c>Plugin</c>.</summary>
    public required string TargetType { get; init; }

    /// <summary>Identifier of the target, when it has one.</summary>
    public string? TargetId { get; init; }

    /// <summary>Outcome of the action; defaults to <c>success</c> when unset.</summary>
    public string? Outcome { get; init; }

    /// <summary>Free-form context; secret/credential values are scrubbed before persistence.</summary>
    public IReadOnlyDictionary<string, object>? Details { get; init; }

    /// <summary>Optional correlation id linking this entry to a request/trace.</summary>
    public Guid? CorrelationId { get; init; }

    /// <summary>Optional source IP address of the actor.</summary>
    public string? IpAddress { get; init; }
}

/// <summary>
/// Writes structured audit entries for mutating Studio actions (Requirement 25.3). Each entry
/// records the actor, action, target, organization, and timestamp. Detail payloads are scrubbed of
/// secret values before persistence (Requirement 25.4). Backed by the platform's
/// <see cref="IAuditLogger"/> so Studio entries flow through the same durable export path as the
/// rest of the platform. Auditing never fails the primary action.
/// </summary>
public interface IStudioAuditWriter
{
    /// <summary>Records an audit entry for <paramref name="action"/> using the given context.</summary>
    Task RecordAsync(StudioAuditAction action, StudioAuditContext context, CancellationToken ct = default);
}
