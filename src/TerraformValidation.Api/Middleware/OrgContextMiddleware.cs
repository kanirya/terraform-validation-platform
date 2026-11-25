using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Middleware;

/// <summary>
/// Establishes the ambient organization context for the current request before any database access
/// (Requirement 10.1) and tears it down when the request completes so the value cannot leak to a
/// subsequent request on a pooled connection or a reused thread (Requirement 10.2).
/// <para>
/// The org is taken from the authenticated, server-signed JWT <c>org_id</c> claim. When that claim
/// is absent, the middleware falls back to the org already resolved and membership-validated by
/// <see cref="OrgScopeMiddleware"/> (<c>HttpContext.Items["OrgId"]</c>) — this covers the
/// <c>X-Organization-Id</c> header path and the local-mode default org. Both sources are trusted
/// only after authentication has run, so this middleware MUST be registered after
/// <c>UseAuthentication()</c> and after <see cref="OrgScopeMiddleware"/>.
/// </para>
/// <para>
/// When no org can be resolved, no scope is established: <see cref="IOrgContextAccessor.CurrentOrg"/>
/// stays null, <c>app.current_org</c> is left empty, and org-scoped RLS predicates match no rows
/// (Requirement 10.4).
/// </para>
/// </summary>
public class OrgContextMiddleware
{
    /// <summary>Key used by <see cref="OrgScopeMiddleware"/> to publish the resolved org.</summary>
    private const string OrgItemKey = "OrgId";

    private readonly RequestDelegate _next;

    public OrgContextMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var orgId = ResolveOrg(context);

        if (orgId is null)
        {
            await _next(context);
            return;
        }

        // Pin the org for the whole request. Disposal restores the previous (null) value so the
        // AsyncLocal cannot be observed by the next request handled on this execution context.
        using (OrgContextAccessor.BeginScope(orgId.Value))
        {
            await _next(context);
        }
    }

    private static Guid? ResolveOrg(HttpContext context)
    {
        // Trusted, server-signed claim first.
        var claim = context.User?.FindFirst("org_id")?.Value;
        if (Guid.TryParse(claim, out var fromClaim))
        {
            return fromClaim;
        }

        // Fallback: org already resolved (and membership-validated in cloud mode) by OrgScopeMiddleware.
        if (context.Items.TryGetValue(OrgItemKey, out var item)
            && Guid.TryParse(item as string, out var fromItems))
        {
            return fromItems;
        }

        return null;
    }
}
