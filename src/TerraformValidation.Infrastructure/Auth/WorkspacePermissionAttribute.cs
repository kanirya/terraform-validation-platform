using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Infrastructure.Persistence;

// Re-export for convenience — controllers can use either the TypeFilter pattern or this helper attribute.

namespace TerraformValidation.Infrastructure.Auth;

/// <summary>
/// Action filter that enforces workspace-level permissions.
/// Use via [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "plan" })].
/// Extracts workspaceId from route ("workspaceId" or "id"), resolves the user's effective
/// permissions, and returns 403 if the required permission flag is not set.
/// In local/dev mode, users with the "admin" role claim bypass the check.
/// </summary>
public class WorkspacePermissionAttribute : IAsyncActionFilter
{
    private readonly string _requiredPermission;
    private readonly WorkspacePermissionResolver _resolver;
    private readonly PlatformDbContext _db;

    public WorkspacePermissionAttribute(
        string requiredPermission,
        WorkspacePermissionResolver resolver,
        PlatformDbContext db)
    {
        _requiredPermission = requiredPermission;
        _resolver = resolver;
        _db = db;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var user = context.HttpContext.User;

        // Local/dev mode: synthetic admin identity bypass
        if (user.IsInRole("admin"))
        {
            await next();
            return;
        }

        // Extract userId from JWT claims
        var userIdClaim = user.FindFirst(ClaimTypes.NameIdentifier)?.Value
                       ?? user.FindFirst("sub")?.Value;

        if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
        {
            context.Result = new ObjectResult(new
            {
                error = new { code = "FORBIDDEN", message = "Unable to identify user from token" }
            })
            { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        // Extract workspaceId from route or resolve from runId
        Guid? workspaceId = ExtractWorkspaceIdFromRoute(context);

        if (workspaceId is null)
        {
            // Try to resolve from runId route parameter (for RunsController endpoints)
            workspaceId = await ResolveWorkspaceIdFromRunAsync(context);
        }

        if (workspaceId is null)
        {
            // Try to resolve from request body (for destroy endpoint with DestroyRequest)
            workspaceId = ExtractWorkspaceIdFromBody(context);
        }

        if (workspaceId is null)
        {
            context.Result = new ObjectResult(new
            {
                error = new { code = "FORBIDDEN", message = "Unable to determine workspace for permission check" }
            })
            { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        var permissions = await _resolver.ResolveAsync(userId, workspaceId.Value);

        if (permissions is null || !HasPermission(permissions, _requiredPermission))
        {
            context.Result = new ObjectResult(new
            {
                error = new
                {
                    code = "FORBIDDEN",
                    message = $"You do not have '{_requiredPermission}' permission on this workspace"
                }
            })
            { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        await next();
    }

    private static Guid? ExtractWorkspaceIdFromRoute(ActionExecutingContext context)
    {
        // Try "workspaceId" first, then "id"
        if (context.RouteData.Values.TryGetValue("workspaceId", out var wsVal)
            && Guid.TryParse(wsVal?.ToString(), out var wsId))
        {
            return wsId;
        }

        if (context.RouteData.Values.TryGetValue("id", out var idVal)
            && Guid.TryParse(idVal?.ToString(), out var id))
        {
            return id;
        }

        return null;
    }

    private async Task<Guid?> ResolveWorkspaceIdFromRunAsync(ActionExecutingContext context)
    {
        if (!context.RouteData.Values.TryGetValue("runId", out var runIdVal)
            || !Guid.TryParse(runIdVal?.ToString(), out var runId))
        {
            return null;
        }

        var run = await _db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId);
        if (run?.SourceRef?.Repository is null) return null;

        var workspace = await _db.Workspaces.AsNoTracking()
            .FirstOrDefaultAsync(w => w.TerraformDirectoryPath == run.SourceRef.Repository);

        return workspace?.Id;
    }

    private static Guid? ExtractWorkspaceIdFromBody(ActionExecutingContext context)
    {
        // Look for a WorkspaceId property in action arguments (e.g., DestroyRequest)
        foreach (var arg in context.ActionArguments.Values)
        {
            if (arg is null) continue;

            var prop = arg.GetType().GetProperty("WorkspaceId");
            if (prop is not null && prop.PropertyType == typeof(Guid))
            {
                return (Guid)prop.GetValue(arg)!;
            }
        }

        return null;
    }

    private static bool HasPermission(EffectivePermissionsDto permissions, string requiredPermission)
    {
        return requiredPermission.ToLowerInvariant() switch
        {
            "plan" => permissions.CanPlan,
            "apply" => permissions.CanApply,
            "destroy" => permissions.CanDestroy,
            "variables" => permissions.CanManageVariables,
            "settings" => permissions.CanManageSettings,
            "delete" => permissions.CanDelete,
            "read" => true, // any resolved permission means at least read access
            _ => false
        };
    }
}


/// <summary>
/// Convenience attribute for clean usage on controller actions.
/// Usage: [RequireWorkspacePermission("plan")]
/// Equivalent to: [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "plan" })]
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public class RequireWorkspacePermissionAttribute : TypeFilterAttribute
{
    public RequireWorkspacePermissionAttribute(string permission)
        : base(typeof(WorkspacePermissionAttribute))
    {
        Arguments = new object[] { permission };
    }
}
