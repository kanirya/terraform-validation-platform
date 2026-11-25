using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

public class WorkspacePermissionResolver
{
    private readonly PermissionService _permissionService;
    private readonly PlatformDbContext _db;

    public WorkspacePermissionResolver(PermissionService permissionService, PlatformDbContext db)
    {
        _permissionService = permissionService;
        _db = db;
    }

    public async Task<EffectivePermissionsDto?> ResolveAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
    {
        // Check org admin first
        var workspace = await _db.Workspaces.FindAsync(new object[] { workspaceId }, ct);
        if (workspace?.OrganizationId is not null)
        {
            var isAdmin = await _permissionService.IsOrgAdminAsync(userId, workspace.OrganizationId.Value, ct);
            if (isAdmin)
            {
                return new EffectivePermissionsDto(
                    AccessLevel: "admin",
                    CanPlan: true,
                    CanApply: true,
                    CanDestroy: true,
                    CanManageVariables: true,
                    CanManageSettings: true,
                    CanDelete: true,
                    ContributingTeams: new List<string> { "Organization Admin" }
                );
            }
        }

        // Get merged access from PermissionService
        var access = await _permissionService.GetWorkspaceAccessAsync(userId, workspaceId, ct);
        if (access is null) return null;

        // Query contributing team names
        var userTeamIds = await _db.Set<TeamMember>()
            .Where(tm => tm.UserId == userId)
            .Select(tm => tm.TeamId)
            .ToListAsync(ct);

        var contributingTeams = await _db.Set<TeamWorkspaceAccess>()
            .Where(a => userTeamIds.Contains(a.TeamId) && a.WorkspaceId == workspaceId)
            .Select(a => a.Team.Name)
            .ToListAsync(ct);

        return new EffectivePermissionsDto(
            AccessLevel: access.AccessLevel,
            CanPlan: access.CanPlan,
            CanApply: access.CanApply,
            CanDestroy: access.CanDestroy,
            CanManageVariables: access.CanManageVariables,
            CanManageSettings: access.CanManageSettings,
            CanDelete: access.CanDelete,
            ContributingTeams: contributingTeams
        );
    }
}
