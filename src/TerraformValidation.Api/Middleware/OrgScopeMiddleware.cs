using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Middleware;

/// <summary>
/// Extracts org ID from JWT org_id claim or X-Organization-Id header.
/// In cloud mode: validates that the authenticated user is actually a member of the requested org.
/// Prevents cross-tenant IDOR attacks.
/// </summary>
public class OrgScopeMiddleware
{
    private readonly RequestDelegate _next;
    private readonly string _mode;

    public OrgScopeMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        _mode = configuration["Platform:DeploymentMode"] ?? "cloud";
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";

        // Skip auth and health endpoints
        if (path.StartsWith("/api/v1/auth/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/v1/auth", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
            // Liveness/readiness probes carry no organization context (Requirements 5.1, 5.2).
            || path.StartsWith("/health", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/metrics", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        // Get org from JWT claim first (trusted, signed by server)
        string? orgId = context.User?.FindFirst("org_id")?.Value;

        // If no JWT claim, check header
        if (string.IsNullOrEmpty(orgId))
        {
            orgId = context.Request.Headers["X-Organization-Id"].FirstOrDefault();

            // CRITICAL: In cloud mode, verify user is a member of the requested org
            if (!string.IsNullOrEmpty(orgId) && _mode.Equals("cloud", StringComparison.OrdinalIgnoreCase))
            {
                var userId = context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? context.User?.FindFirst("sub")?.Value;

                if (!string.IsNullOrEmpty(userId) && Guid.TryParse(userId, out var userGuid) && Guid.TryParse(orgId, out var orgGuid))
                {
                    var db = context.RequestServices.GetRequiredService<PlatformDbContext>();
                    var isMember = await db.OrganizationMembers
                        .AnyAsync(m => m.UserId == userGuid && m.OrganizationId == orgGuid);

                    if (!isMember)
                    {
                        context.Response.StatusCode = 403;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsync(
                            """{"error":{"code":"FORBIDDEN","message":"You are not a member of this organization"}}""");
                        return;
                    }
                }
            }
        }

        if (!string.IsNullOrEmpty(orgId))
        {
            context.Items["OrgId"] = orgId;
        }
        else if (_mode.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            context.Items["OrgId"] = "00000000-0000-0000-0000-000000000001";
        }
        else if (_mode.Equals("cloud", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = 400;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                """{"error":{"code":"ORG_REQUIRED","message":"X-Organization-Id header or org_id claim is required"}}""");
            return;
        }

        await _next(context);
    }
}
