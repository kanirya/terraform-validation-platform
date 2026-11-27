using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

/// <summary>
/// Decides whether the current user may act on a workspace or a run.
/// <list type="bullet">
/// <item>Local mode (single user, synthetic "LocalDev" identity): everything is allowed.</item>
/// <item>Cloud mode: access comes only from <see cref="WorkspacePermissionResolver"/>, which grants org
/// admins full access to workspaces <i>in their own organization</i> and team members their team
/// permissions. A global "admin" role claim no longer bypasses the check, and runs that cannot be
/// tied to a workspace are not visible at all.</item>
/// </list>
/// </summary>
public class WorkspaceAccessService
{
    public const string LocalAuthenticationType = "LocalDev";

    private readonly PlatformDbContext _db;
    private readonly WorkspacePermissionResolver _resolver;
    private readonly bool _localMode;

    public WorkspaceAccessService(PlatformDbContext db, WorkspacePermissionResolver resolver, IConfiguration configuration)
    {
        _db = db;
        _resolver = resolver;
        _localMode = (configuration["Platform:DeploymentMode"] ?? "cloud").Equals("local", StringComparison.OrdinalIgnoreCase);
    }

    public bool IsLocalMode => _localMode;

    /// <summary>True for the synthetic identity that local mode assigns to unauthenticated requests.</summary>
    public static bool IsLocalIdentity(ClaimsPrincipal user) =>
        user.Identity?.AuthenticationType == LocalAuthenticationType;

    public static Guid? GetUserId(ClaimsPrincipal user)
    {
        var raw = user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.FindFirst("sub")?.Value;
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    public async Task<bool> CanAccessWorkspaceAsync(ClaimsPrincipal user, Guid workspaceId, string permission, CancellationToken ct = default)
    {
        if (_localMode) return true;
        var userId = GetUserId(user);
        if (userId is null) return false;
        var permissions = await _resolver.ResolveAsync(userId.Value, workspaceId, ct);
        return permissions is not null && HasPermission(permissions, permission);
    }

    /// <summary>The workspace a run belongs to: its WorkspaceId, or (for older runs) the workspace with its directory.</summary>
    public async Task<Guid?> ResolveRunWorkspaceIdAsync(Run run, CancellationToken ct = default)
    {
        if (run.WorkspaceId is { } id) return id;
        var path = run.SourceRef?.Repository;
        if (string.IsNullOrWhiteSpace(path)) return null;
        var matches = await _db.Workspaces.AsNoTracking()
            .Where(w => w.TerraformDirectoryPath == path)
            .Select(w => w.Id)
            .Take(2)
            .ToListAsync(ct);
        return matches.Count == 1 ? matches[0] : null; // ambiguous paths are not guessed
    }

    public async Task<bool> CanAccessRunAsync(ClaimsPrincipal user, Run run, string permission, CancellationToken ct = default)
    {
        if (_localMode) return true;
        var workspaceId = await ResolveRunWorkspaceIdAsync(run, ct);
        return workspaceId is not null && await CanAccessWorkspaceAsync(user, workspaceId.Value, permission, ct);
    }

    /// <summary>Workspace ids the user may read in cloud mode; null in local mode (no restriction).</summary>
    public async Task<HashSet<Guid>?> ReadableWorkspaceIdsAsync(ClaimsPrincipal user, Guid? organizationId, CancellationToken ct = default)
    {
        if (_localMode) return null;
        var userId = GetUserId(user);
        var result = new HashSet<Guid>();
        if (userId is null || organizationId is null) return result;

        var ids = await _db.Workspaces.AsNoTracking()
            .Where(w => w.OrganizationId == organizationId)
            .Select(w => w.Id)
            .ToListAsync(ct);
        foreach (var id in ids)
        {
            var permissions = await _resolver.ResolveAsync(userId.Value, id, ct);
            if (permissions is not null) result.Add(id);
        }
        return result;
    }

    public static bool HasPermission(EffectivePermissionsDto permissions, string requiredPermission) =>
        requiredPermission.ToLowerInvariant() switch
        {
            "plan" => permissions.CanPlan,
            "apply" => permissions.CanApply,
            "destroy" => permissions.CanDestroy,
            "variables" => permissions.CanManageVariables,
            "settings" => permissions.CanManageSettings,
            "delete" => permissions.CanDelete,
            "read" => true, // any resolved permission includes read access
            _ => false
        };
}
