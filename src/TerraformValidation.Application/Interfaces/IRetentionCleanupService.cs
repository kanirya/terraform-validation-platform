namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Automatic retention enforcement for the platform's internal audit log storage
/// (Requirement 24). Audit entries whose age exceeds their organization's configured
/// retention period are permanently deleted from the platform database. Deletion applies
/// only to the internal store and never affects data already delivered to external
/// Export_Destinations (Requirement 24.6), because those deliveries are independent copies
/// held outside the platform database.
/// </summary>
public interface IRetentionCleanupService
{
    /// <summary>
    /// Retention periods (in days) an organization admin may configure (Requirement 24.2).
    /// Excludes the "indefinite" sentinel, which disables deletion entirely.
    /// </summary>
    IReadOnlyCollection<int> AllowedRetentionPeriods { get; }

    /// <summary>
    /// Retention period applied to organizations that have not configured a policy
    /// (Requirement 24.4).
    /// </summary>
    int DefaultRetentionDays { get; }

    /// <summary>
    /// Returns true when the supplied retention period is a valid configurable value,
    /// including the "indefinite" sentinel.
    /// </summary>
    bool IsAllowedRetentionPeriod(int days);

    /// <summary>
    /// Evaluates every organization with audit entries and deletes entries older than the
    /// organization's resolved retention period. Organizations configured as "indefinite"
    /// are skipped.
    /// </summary>
    Task<RetentionCleanupResult> RunCleanupAsync(CancellationToken ct = default);
}

/// <summary>
/// Summary of a single retention cleanup pass, useful for logging and testing.
/// </summary>
public sealed record RetentionCleanupResult(int OrganizationsEvaluated, int OrganizationsCleaned, int EntriesDeleted);
