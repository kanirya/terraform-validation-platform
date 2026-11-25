using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class DashboardService : IDashboardService
{
    private readonly PlatformDbContext _db;
    private readonly ILogger<DashboardService> _logger;

    private static readonly string[] PermissionActions = new[]
    {
        "workspace_access_granted", "workspace_access_revoked",
        "permissions_updated", "org_role_changed", "role_changed"
    };

    public DashboardService(PlatformDbContext db, ILogger<DashboardService> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<DashboardResponse> GetDashboardAsync(Guid userId, Guid orgId, CancellationToken ct = default)
    {
        // Resolve accessible workspaces
        var isAdmin = await _db.OrganizationMembers
            .AnyAsync(m => m.UserId == userId && m.OrganizationId == orgId && m.Role == "admin", ct);

        var accessibleWorkspaces = await GetAccessibleWorkspacesAsync(userId, orgId, isAdmin, ct);
        var workspaceIds = accessibleWorkspaces.Select(w => w.Id).ToList();
        var workspaceMap = accessibleWorkspaces.ToDictionary(w => w.Id);
        // Build a map of TerraformDirectoryPath -> Workspace for run matching
        var pathToWorkspace = accessibleWorkspaces
            .GroupBy(w => w.TerraformDirectoryPath.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First());

        // Fetch all runs that match accessible workspaces (by SourceRef.Repository matching TerraformDirectoryPath)
        List<Run> allRuns;
        try
        {
            allRuns = await _db.Runs
                .Include(r => r.Report)
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync(ct);
        }
        catch
        {
            // Reports table may not exist — fall back to runs without reports
            allRuns = await _db.Runs
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync(ct);
        }

        var accessiblePaths = new HashSet<string>(
            accessibleWorkspaces.Select(w => w.TerraformDirectoryPath.ToLowerInvariant()));

        var matchedRuns = allRuns
            .Where(r => r.SourceRef?.Repository != null &&
                        accessiblePaths.Contains(r.SourceRef.Repository.ToLowerInvariant()))
            .ToList();

        // Run all sections, catching failures individually
        var healthTask = SafeExecute(() => BuildWorkspaceHealth(accessibleWorkspaces, matchedRuns, pathToWorkspace),
            new WorkspaceHealthDto(0, 0, 0, 0, 0), "WorkspaceHealth");
        var runsTask = SafeExecute(() => BuildRecentRuns(matchedRuns, pathToWorkspace),
            new List<RecentRunDto>(), "RecentRuns");
        var resourceTask = SafeExecute(() => BuildResourceSummary(accessibleWorkspaces, matchedRuns, pathToWorkspace),
            new ResourceSummaryDto(0, new List<ResourceTypeCount>()), "ResourceSummary");
        var costTask = SafeExecute(() => BuildCostOverview(accessibleWorkspaces, matchedRuns, pathToWorkspace),
            new CostOverviewDto(0, "USD", new List<WorkspaceCostDto>()), "CostOverview");
        var recentWsTask = SafeExecute(() => BuildRecentWorkspaces(accessibleWorkspaces),
            new List<RecentWorkspaceDto>(), "RecentWorkspaces");
        var teamTask = isAdmin
            ? SafeExecute(() => BuildTeamActivity(orgId, ct),
                (TeamActivityDto?)null, "TeamActivity")
            : Task.FromResult<TeamActivityDto?>(null);

        await Task.WhenAll(healthTask, runsTask, resourceTask, costTask, recentWsTask, teamTask);

        return new DashboardResponse(
            WorkspaceHealth: await healthTask,
            RecentRuns: await runsTask,
            ResourceSummary: await resourceTask,
            CostOverview: await costTask,
            RecentWorkspaces: await recentWsTask,
            TeamActivity: await teamTask);
    }

    private async Task<List<WorkspaceEntity>> GetAccessibleWorkspacesAsync(
        Guid userId, Guid orgId, bool isAdmin, CancellationToken ct)
    {
        if (isAdmin)
        {
            return await _db.Workspaces
                .Where(w => w.OrganizationId == orgId)
                .ToListAsync(ct);
        }

        var accessibleWorkspaceIds = await _db.TeamMembers
            .Where(tm => tm.UserId == userId)
            .SelectMany(tm => _db.TeamWorkspaceAccess
                .Where(twa => twa.TeamId == tm.TeamId)
                .Select(twa => twa.WorkspaceId))
            .Distinct()
            .ToListAsync(ct);

        return await _db.Workspaces
            .Where(w => w.OrganizationId == orgId && accessibleWorkspaceIds.Contains(w.Id))
            .ToListAsync(ct);
    }

    private WorkspaceEntity? FindWorkspaceForRun(Run run, Dictionary<string, WorkspaceEntity> pathToWorkspace)
    {
        if (run.SourceRef?.Repository == null) return null;
        pathToWorkspace.TryGetValue(run.SourceRef.Repository.ToLowerInvariant(), out var ws);
        return ws;
    }

    private Task<WorkspaceHealthDto> BuildWorkspaceHealth(
        List<WorkspaceEntity> workspaces, List<Run> runs,
        Dictionary<string, WorkspaceEntity> pathToWorkspace)
    {
        // Group runs by workspace, take most recent per workspace
        var latestRunByWorkspace = new Dictionary<Guid, Run>();
        foreach (var run in runs)
        {
            var ws = FindWorkspaceForRun(run, pathToWorkspace);
            if (ws == null) continue;
            if (!latestRunByWorkspace.ContainsKey(ws.Id))
                latestRunByWorkspace[ws.Id] = run; // runs are already ordered by CreatedAt desc
        }

        int healthy = 0, errored = 0, running = 0, idle = 0;
        foreach (var ws in workspaces)
        {
            if (!latestRunByWorkspace.TryGetValue(ws.Id, out var latestRun))
            {
                idle++;
                continue;
            }

            switch (latestRun.Status)
            {
                case RunStatus.Success:
                    healthy++;
                    break;
                case RunStatus.Failed:
                case RunStatus.TimedOut:
                    errored++;
                    break;
                case RunStatus.Running:
                case RunStatus.Queued:
                    running++;
                    break;
                default: // Cancelled or unknown
                    idle++;
                    break;
            }
        }

        return Task.FromResult(new WorkspaceHealthDto(workspaces.Count, healthy, errored, running, idle));
    }

    private Task<List<RecentRunDto>> BuildRecentRuns(
        List<Run> runs, Dictionary<string, WorkspaceEntity> pathToWorkspace)
    {
        var result = runs
            .Take(20)
            .Select(r =>
            {
                var ws = FindWorkspaceForRun(r, pathToWorkspace);
                return new RecentRunDto(
                    RunId: r.Id,
                    WorkspaceId: ws?.Id ?? Guid.Empty,
                    WorkspaceName: ws?.Name ?? "Unknown",
                    Status: r.Status.ToString(),
                    DurationMs: r.DurationMs,
                    InitiatedBy: r.InitiatedBy,
                    CreatedAt: r.CreatedAt);
            })
            .ToList();

        return Task.FromResult(result);
    }

    private Task<ResourceSummaryDto> BuildResourceSummary(
        List<WorkspaceEntity> workspaces, List<Run> runs,
        Dictionary<string, WorkspaceEntity> pathToWorkspace)
    {
        // For each workspace, find the most recent successful run with a Report containing PlanSummary
        var latestSuccessfulByWorkspace = new Dictionary<Guid, Run>();
        foreach (var run in runs)
        {
            if (run.Status != RunStatus.Success || run.Report?.PlanSummary == null) continue;
            var ws = FindWorkspaceForRun(run, pathToWorkspace);
            if (ws == null) continue;
            if (!latestSuccessfulByWorkspace.ContainsKey(ws.Id))
                latestSuccessfulByWorkspace[ws.Id] = run;
        }

        var totalResources = latestSuccessfulByWorkspace.Values
            .Sum(r => r.Report!.PlanSummary!.TotalChanges);

        // Extract resource types from RiskClassifications
        var resourceTypeCounts = latestSuccessfulByWorkspace.Values
            .Where(r => r.Report!.RiskClassifications != null)
            .SelectMany(r => r.Report!.RiskClassifications!)
            .GroupBy(rc => rc.ResourceType)
            .Select(g => new ResourceTypeCount(g.Key, g.Count()))
            .OrderByDescending(rt => rt.Count)
            .Take(10)
            .ToList();

        return Task.FromResult(new ResourceSummaryDto(totalResources, resourceTypeCounts));
    }

    private Task<CostOverviewDto> BuildCostOverview(
        List<WorkspaceEntity> workspaces, List<Run> runs,
        Dictionary<string, WorkspaceEntity> pathToWorkspace)
    {
        // For each workspace, find the most recent successful run with CostEstimation
        var latestCostByWorkspace = new Dictionary<Guid, (WorkspaceEntity Ws, Run Run)>();
        foreach (var run in runs)
        {
            if (run.Status != RunStatus.Success || run.Report?.CostEstimation == null) continue;
            var ws = FindWorkspaceForRun(run, pathToWorkspace);
            if (ws == null) continue;
            if (!latestCostByWorkspace.ContainsKey(ws.Id))
                latestCostByWorkspace[ws.Id] = (ws, run);
        }

        var totalMonthlyCost = latestCostByWorkspace.Values
            .Sum(x => x.Run.Report!.CostEstimation!.TotalMonthlyCost);

        var topWorkspaces = latestCostByWorkspace.Values
            .Select(x => new WorkspaceCostDto(
                x.Ws.Id, x.Ws.Name, x.Run.Report!.CostEstimation!.TotalMonthlyCost))
            .OrderByDescending(w => w.MonthlyCost)
            .Take(5)
            .ToList();

        var currency = latestCostByWorkspace.Values
            .Select(x => x.Run.Report!.CostEstimation!.Currency)
            .FirstOrDefault() ?? "USD";

        return Task.FromResult(new CostOverviewDto(totalMonthlyCost, currency, topWorkspaces));
    }

    private Task<List<RecentWorkspaceDto>> BuildRecentWorkspaces(List<WorkspaceEntity> workspaces)
    {
        var result = workspaces
            .OrderByDescending(w => w.UpdatedAt)
            .Take(5)
            .Select(w => new RecentWorkspaceDto(w.Id, w.Name, w.UpdatedAt))
            .ToList();

        return Task.FromResult(result);
    }

    private async Task<TeamActivityDto?> BuildTeamActivity(Guid orgId, CancellationToken ct)
    {
        var recentAuditEntries = await _db.AccessAuditLogs
            .Where(l => l.OrganizationId == orgId)
            .Include(l => l.Actor)
            .Include(l => l.TargetUser)
            .Include(l => l.Team)
            .Include(l => l.Workspace)
            .OrderByDescending(l => l.Timestamp)
            .Take(10)
            .Select(l => new DashboardAuditEntryDto(
                l.Action,
                l.Actor.FullName,
                l.TargetUser != null ? l.TargetUser.FullName : null,
                l.Team != null ? l.Team.Name : null,
                l.Workspace != null ? l.Workspace.Name : null,
                l.Details,
                l.Timestamp))
            .ToListAsync(ct);

        var activeMemberCount = await _db.OrganizationMembers
            .Where(m => m.OrganizationId == orgId)
            .Join(_db.Users.Where(u => u.IsActive), m => m.UserId, u => u.Id, (m, u) => m)
            .CountAsync(ct);

        var recentPermissionChanges = await _db.AccessAuditLogs
            .Where(l => l.OrganizationId == orgId && PermissionActions.Contains(l.Action))
            .Include(l => l.Actor)
            .Include(l => l.TargetUser)
            .Include(l => l.Team)
            .Include(l => l.Workspace)
            .OrderByDescending(l => l.Timestamp)
            .Take(5)
            .Select(l => new DashboardAuditEntryDto(
                l.Action,
                l.Actor.FullName,
                l.TargetUser != null ? l.TargetUser.FullName : null,
                l.Team != null ? l.Team.Name : null,
                l.Workspace != null ? l.Workspace.Name : null,
                l.Details,
                l.Timestamp))
            .ToListAsync(ct);

        return new TeamActivityDto(recentAuditEntries, activeMemberCount, recentPermissionChanges);
    }

    private async Task<T> SafeExecute<T>(Func<Task<T>> action, T fallback, string section)
    {
        try
        {
            return await action();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Dashboard section {Section} failed, returning default", section);
            return fallback;
        }
    }

    private Task<T> SafeExecute<T>(Func<T> action, T fallback, string section)
    {
        try
        {
            return Task.FromResult(action());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Dashboard section {Section} failed, returning default", section);
            return Task.FromResult(fallback);
        }
    }
}
