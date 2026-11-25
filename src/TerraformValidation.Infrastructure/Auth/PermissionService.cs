using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

public class PermissionService
{
    private readonly PlatformDbContext _db;

    public PermissionService(PlatformDbContext db) => _db = db;

    /// <summary>Check if user is org admin</summary>
    public async Task<bool> IsOrgAdminAsync(Guid userId, Guid orgId, CancellationToken ct = default)
    {
        return await _db.Set<OrganizationMember>()
            .AnyAsync(m => m.UserId == userId && m.OrganizationId == orgId && m.Role == "admin", ct);
    }

    /// <summary>Check if user has access to a workspace via team membership</summary>
    public async Task<TeamWorkspaceAccess?> GetWorkspaceAccessAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
    {
        // First check if user is org admin (has full access)
        var workspace = await _db.Workspaces.FindAsync(new object[] { workspaceId }, ct);
        if (workspace?.OrganizationId is not null)
        {
            var isAdmin = await IsOrgAdminAsync(userId, workspace.OrganizationId.Value, ct);
            if (isAdmin) return new TeamWorkspaceAccess
            {
                AccessLevel = "admin", CanPlan = true, CanApply = true, CanDestroy = true,
                CanManageVariables = true, CanManageSettings = true, CanDelete = true,
            };
        }

        // Check team-based access — fetch ALL records and merge as union
        var userTeamIds = await _db.Set<TeamMember>()
            .Where(tm => tm.UserId == userId)
            .Select(tm => tm.TeamId)
            .ToListAsync(ct);

        var allAccess = await _db.Set<TeamWorkspaceAccess>()
            .Where(a => userTeamIds.Contains(a.TeamId) && a.WorkspaceId == workspaceId)
            .ToListAsync(ct);

        if (allAccess.Count == 0) return null;
        if (allAccess.Count == 1) return allAccess[0];

        // Merge flags as union (logical OR across all records)
        var merged = new TeamWorkspaceAccess
        {
            TeamId = allAccess[0].TeamId,
            WorkspaceId = workspaceId,
            AccessLevel = allAccess.Any(a => a.AccessLevel == "admin") ? "admin"
                        : allAccess.Any(a => a.AccessLevel == "write") ? "write"
                        : allAccess.Any(a => a.AccessLevel == "plan") ? "plan"
                        : "read",
            CanPlan = allAccess.Any(a => a.CanPlan),
            CanApply = allAccess.Any(a => a.CanApply),
            CanDestroy = allAccess.Any(a => a.CanDestroy),
            CanManageVariables = allAccess.Any(a => a.CanManageVariables),
            CanManageSettings = allAccess.Any(a => a.CanManageSettings),
            CanDelete = allAccess.Any(a => a.CanDelete),
        };

        return merged;
    }

    /// <summary>Check if user can perform a specific action on a workspace</summary>
    public async Task<bool> CanAsync(Guid userId, Guid workspaceId, string action, CancellationToken ct = default)
    {
        var access = await GetWorkspaceAccessAsync(userId, workspaceId, ct);
        if (access is null) return false;

        return action switch
        {
            "read" => true, // any access level can read
            "plan" => access.CanPlan,
            "apply" => access.CanApply,
            "destroy" => access.CanDestroy,
            "variables" => access.CanManageVariables,
            "settings" => access.CanManageSettings,
            "delete" => access.CanDelete,
            _ => access.AccessLevel == "admin",
        };
    }

    /// <summary>Check if user has the required org-level role</summary>
    public async Task<bool> HasOrgPermissionAsync(Guid userId, Guid orgId, string requiredRole, CancellationToken ct = default)
    {
        var member = await _db.Set<OrganizationMember>()
            .FirstOrDefaultAsync(m => m.UserId == userId && m.OrganizationId == orgId, ct);
        if (member is null) return false;

        return requiredRole switch
        {
            "admin" => member.Role == "admin",
            "manager" => member.Role is "admin" or "manager",
            "operator" => member.Role is "admin" or "manager" or "operator",
            "viewer" => true, // any member can view
            _ => member.Role == "admin",
        };
    }

    /// <summary>Check if user has the required team-level role</summary>
    public async Task<bool> HasTeamPermissionAsync(Guid userId, Guid teamId, string requiredRole, CancellationToken ct = default)
    {
        // Org admins always have team access
        var team = await _db.Set<Team>().FindAsync(new object[] { teamId }, ct);
        if (team is not null)
        {
            var isOrgAdmin = await IsOrgAdminAsync(userId, team.OrganizationId, ct);
            if (isOrgAdmin) return true;
        }

        var member = await _db.Set<TeamMember>()
            .FirstOrDefaultAsync(m => m.UserId == userId && m.TeamId == teamId, ct);
        if (member is null) return false;

        return requiredRole switch
        {
            "admin" => member.Role is "admin" or "manager",
            "manager" => member.Role is "admin" or "manager",
            "member" => true,
            _ => member.Role is "admin" or "manager",
        };
    }
}
