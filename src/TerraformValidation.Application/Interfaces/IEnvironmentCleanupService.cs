namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Auto-cleanup policy for idle development workspaces (Requirement 7.3, 7.4, 7.5).
/// Development workspaces with no runs for a configurable period are archived, and members
/// receive a warning notification a fixed number of days before archival.
/// </summary>
public interface IEnvironmentCleanupService
{
    /// <summary>
    /// Number of days before the archival deadline that members are warned (Requirement 7.4).
    /// </summary>
    int NotificationLeadDays { get; }

    /// <summary>
    /// The cleanup periods (in days) an organization admin may configure (Requirement 7.5).
    /// </summary>
    IReadOnlyCollection<int> AllowedCleanupPeriods { get; }

    /// <summary>
    /// Returns true when the supplied cleanup period is one of the allowed values.
    /// </summary>
    bool IsAllowedCleanupPeriod(int days);

    /// <summary>
    /// Evaluates all development workspaces, archiving those idle beyond the configured cleanup
    /// period and sending pending-archival warnings to those approaching it.
    /// </summary>
    Task<EnvironmentCleanupResult> RunCleanupAsync(CancellationToken ct = default);
}

/// <summary>
/// Summary of a single cleanup pass, useful for logging and testing.
/// </summary>
public sealed record EnvironmentCleanupResult(int WorkspacesEvaluated, int Archived, int NotificationsSent);
