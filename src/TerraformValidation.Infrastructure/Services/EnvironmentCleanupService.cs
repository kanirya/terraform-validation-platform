using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Archives idle development workspaces and warns members before archival (Requirement 7.3–7.5).
/// A development workspace is considered idle when it has had no runs for the organization's
/// configured cleanup period (default 30 days). Members are notified <see cref="NotificationLeadDays"/>
/// days before the archival deadline.
/// </summary>
public class EnvironmentCleanupService : IEnvironmentCleanupService
{
    private const string DevelopmentTier = "development";
    private const int DefaultCleanupDays = 30;

    private static readonly int[] AllowedPeriods = { 7, 14, 30, 60, 90 };

    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly IRunRepository _runRepo;
    private readonly IEnvironmentConfigRepository _configRepo;
    private readonly INotificationService _notifications;
    private readonly ILogger<EnvironmentCleanupService> _logger;

    public EnvironmentCleanupService(
        IWorkspaceRepository workspaceRepo,
        IRunRepository runRepo,
        IEnvironmentConfigRepository configRepo,
        INotificationService notifications,
        ILogger<EnvironmentCleanupService> logger)
    {
        _workspaceRepo = workspaceRepo;
        _runRepo = runRepo;
        _configRepo = configRepo;
        _notifications = notifications;
        _logger = logger;
    }

    public int NotificationLeadDays => 7;

    public IReadOnlyCollection<int> AllowedCleanupPeriods => AllowedPeriods;

    public bool IsAllowedCleanupPeriod(int days) => AllowedPeriods.Contains(days);

    public async Task<EnvironmentCleanupResult> RunCleanupAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var workspaces = await _workspaceRepo.GetAllAsync(ct: ct);

        var evaluated = 0;
        var archived = 0;
        var notified = 0;

        // Cache resolved cleanup periods per organization to avoid repeated lookups.
        var cleanupDaysByOrg = new Dictionary<Guid, int>();

        foreach (var workspace in workspaces)
        {
            ct.ThrowIfCancellationRequested();

            if (workspace.IsArchived || !IsDevelopment(workspace.EnvironmentTier))
            {
                continue;
            }

            evaluated++;

            // Each workspace belongs to a single organization, and everything below reads or writes
            // org-scoped tables (environment_configs, workspaces, notifications). This worker has no
            // request and therefore no org claim, so the org context is set explicitly before that
            // access; the RLS policies then see the right tenant (Requirement 10.3). Workspaces with
            // no organization run with no context set, matching the NULL-org branch of the policy.
            using (OrgContextScope.ForOrNone(workspace.OrganizationId))
            {
                var cleanupDays = await ResolveCleanupDaysAsync(workspace.OrganizationId, cleanupDaysByOrg, ct);

                var lastActivity = await GetLastActivityAsync(workspace, ct);
                var idleDays = (now - lastActivity).TotalDays;

                if (idleDays >= cleanupDays)
                {
                    await ArchiveAsync(workspace, now, cleanupDays, ct);
                    archived++;
                    continue;
                }

                // Warn members NotificationLeadDays before the archival deadline (Requirement 7.4).
                var warnAfterDays = Math.Max(cleanupDays - NotificationLeadDays, 0);
                var withinWarningWindow = warnAfterDays < cleanupDays && idleDays >= warnAfterDays;

                if (withinWarningWindow)
                {
                    if (workspace.ArchivalNotifiedAt is null)
                    {
                        await NotifyPendingArchivalAsync(workspace, now, cleanupDays, idleDays, ct);
                        workspace.ArchivalNotifiedAt = now;
                        workspace.UpdatedAt = now;
                        await _workspaceRepo.UpdateAsync(workspace, ct);
                        notified++;
                    }
                }
                else if (workspace.ArchivalNotifiedAt is not null)
                {
                    // Activity resumed before archival: clear the warning so a fresh notification is
                    // sent if the workspace becomes idle again.
                    workspace.ArchivalNotifiedAt = null;
                    workspace.UpdatedAt = now;
                    await _workspaceRepo.UpdateAsync(workspace, ct);
                }
            }
        }

        if (archived > 0 || notified > 0)
        {
            _logger.LogInformation(
                "Environment cleanup evaluated {Evaluated} development workspaces: archived {Archived}, warned {Notified}",
                evaluated, archived, notified);
        }

        return new EnvironmentCleanupResult(evaluated, archived, notified);
    }

    private async Task<int> ResolveCleanupDaysAsync(
        Guid? organizationId,
        Dictionary<Guid, int> cache,
        CancellationToken ct)
    {
        if (organizationId is not { } orgId || orgId == Guid.Empty)
        {
            return DefaultCleanupDays;
        }

        if (cache.TryGetValue(orgId, out var cached))
        {
            return cached;
        }

        var config = await _configRepo.GetByOrgAsync(orgId, ct);
        var days = config?.DevAutoCleanupDays ?? DefaultCleanupDays;

        // Guard against out-of-range values persisted by older data (Requirement 7.5).
        if (!IsAllowedCleanupPeriod(days))
        {
            days = DefaultCleanupDays;
        }

        cache[orgId] = days;
        return days;
    }

    private async Task<DateTime> GetLastActivityAsync(WorkspaceEntity workspace, CancellationToken ct)
    {
        var latestRun = await _runRepo.GetLatestByWorkspaceAsync(workspace.Id, ct);

        // With no runs, idleness is measured from workspace creation.
        var activity = latestRun?.CreatedAt ?? workspace.CreatedAt;
        return activity.ToUniversalTime();
    }

    private async Task ArchiveAsync(WorkspaceEntity workspace, DateTime now, int cleanupDays, CancellationToken ct)
    {
        workspace.IsArchived = true;
        workspace.ArchivedAt = now;
        workspace.UpdatedAt = now;
        await _workspaceRepo.UpdateAsync(workspace, ct);

        await _notifications.CreateNotificationsForEventAsync(new NotificationEvent(
            EventType: "workspace.archived",
            Title: "Development workspace archived",
            Message: $"Workspace '{workspace.Name}' was archived after {cleanupDays} days with no runs.",
            ResourceType: "workspace",
            ResourceId: workspace.Id,
            WorkspaceId: workspace.Id,
            OrganizationId: workspace.OrganizationId), ct);

        _logger.LogInformation(
            "Archived idle development workspace {WorkspaceId} ({WorkspaceName}) after {CleanupDays} days",
            workspace.Id, workspace.Name, cleanupDays);
    }

    private async Task NotifyPendingArchivalAsync(
        WorkspaceEntity workspace,
        DateTime now,
        int cleanupDays,
        double idleDays,
        CancellationToken ct)
    {
        var daysUntilArchival = Math.Max((int)Math.Ceiling(cleanupDays - idleDays), 0);

        await _notifications.CreateNotificationsForEventAsync(new NotificationEvent(
            EventType: "workspace.archival_pending",
            Title: "Development workspace scheduled for archival",
            Message: $"Workspace '{workspace.Name}' has had no runs for {(int)idleDays} days and will be " +
                     $"archived in {daysUntilArchival} day(s). Trigger a run to keep it active.",
            ResourceType: "workspace",
            ResourceId: workspace.Id,
            WorkspaceId: workspace.Id,
            OrganizationId: workspace.OrganizationId), ct);
    }

    // Requirement 6.4: a workspace with no environment tier assigned is treated as "development".
    private static bool IsDevelopment(string? environmentTier) =>
        string.IsNullOrWhiteSpace(environmentTier) ||
        environmentTier.Trim().ToLowerInvariant() == DevelopmentTier;
}
