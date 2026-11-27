using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

/// <summary>
/// Action filter that enforces workspace-level permissions.
/// Use via [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "plan" })].
/// The workspace comes from the route ("workspaceId" or "id"), from the run in the route ("runId",
/// using the run's own workspace), or from a <c>WorkspaceId</c> property of the request body.
/// Only the synthetic local-mode identity skips the check; org admins are handled by the resolver,
/// which limits them to workspaces of their own organization.
/// </summary>
public class WorkspacePermissionAttribute : IAsyncActionFilter
{
    private readonly string _requiredPermission;
    private readonly WorkspacePermissionResolver _resolver;
    private readonly PlatformDbContext _db;
    private readonly bool _localMode;

    public WorkspacePermissionAttribute(
        string requiredPermission,
        WorkspacePermissionResolver resolver,
        PlatformDbContext db,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
    {
        _requiredPermission = requiredPermission;
        _resolver = resolver;
        _db = db;
        _localMode = (configuration?["Platform:DeploymentMode"] ?? "cloud").Equals("local", StringComparison.OrdinalIgnoreCase);
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var user = context.HttpContext.User;

        // Local mode is single-user: every request may act on every workspace.
        if (_localMode || WorkspaceAccessService.IsLocalIdentity(user))
        {
            await next();
            return;
        }

        var userId = WorkspaceAccessService.GetUserId(user);
        if (userId is null)
        {
            context.Result = Forbidden("Unable to identify user from token");
            return;
        }

        var workspaceId = ExtractWorkspaceIdFromRoute(context)
            ?? await ResolveWorkspaceIdFromRunAsync(context)
            ?? ExtractWorkspaceIdFromBody(context);

        if (workspaceId is null)
        {
            context.Result = Forbidden("Unable to determine workspace for permission check");
            return;
        }

        var permissions = await _resolver.ResolveAsync(userId.Value, workspaceId.Value);
        if (permissions is null || !WorkspaceAccessService.HasPermission(permissions, _requiredPermission))
        {
            context.Result = Forbidden($"You do not have '{_requiredPermission}' permission on this workspace");
            return;
        }

        await next();
    }

    private static ObjectResult Forbidden(string message) =>
        new(new { error = new { code = "FORBIDDEN", message } }) { StatusCode = StatusCodes.Status403Forbidden };

    private static Guid? ExtractWorkspaceIdFromRoute(ActionExecutingContext context)
    {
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
        if (run is null) return null;
        if (run.WorkspaceId is { } wsId) return wsId;
        if (run.SourceRef?.Repository is null) return null;

        // Older runs without a workspace id: only an unambiguous directory match counts.
        var matches = await _db.Workspaces.AsNoTracking()
            .Where(w => w.TerraformDirectoryPath == run.SourceRef.Repository)
            .Select(w => w.Id)
            .Take(2)
            .ToListAsync();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static Guid? ExtractWorkspaceIdFromBody(ActionExecutingContext context)
    {
        foreach (var arg in context.ActionArguments.Values)
        {
            if (arg is null) continue;

            var prop = arg.GetType().GetProperty("WorkspaceId");
            if (prop is null) continue;
            var value = prop.GetValue(arg);
            if (value is Guid g && g != Guid.Empty) return g;
            if (value is string s && Guid.TryParse(s, out var parsed)) return parsed;
        }

        return null;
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
