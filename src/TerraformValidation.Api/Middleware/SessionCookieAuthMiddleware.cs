using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Middleware;

/// <summary>
/// Authenticates requests via httpOnly secure session cookie.
/// Falls back to JWT Bearer token if no session cookie is present (backward compatibility).
/// Validates CSRF token on state-changing methods (POST, PUT, PATCH, DELETE).
/// </summary>
public class SessionCookieAuthMiddleware
{
    private readonly RequestDelegate _next;
    private const string SessionCookieName = "__Host-Session";
    private const string CsrfHeaderName = "X-CSRF-Token";
    private static readonly HashSet<string> StateMutatingMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "POST", "PUT", "PATCH", "DELETE"
    };

    public SessionCookieAuthMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Skip if already authenticated via JWT Bearer
        if (context.User.Identity?.IsAuthenticated == true)
        {
            await _next(context);
            return;
        }

        // Try session cookie authentication
        if (context.Request.Cookies.TryGetValue(SessionCookieName, out var sessionCookie) && !string.IsNullOrEmpty(sessionCookie))
        {
            var sessionService = context.RequestServices.GetRequiredService<ISessionService>();

            // CSRF validation for state-changing requests
            string? csrfToken = null;
            if (StateMutatingMethods.Contains(context.Request.Method))
            {
                csrfToken = context.Request.Headers[CsrfHeaderName].FirstOrDefault();
                if (string.IsNullOrEmpty(csrfToken))
                {
                    context.Response.StatusCode = 403;
                    await context.Response.WriteAsJsonAsync(new { error = "CSRF token required for state-changing requests" });
                    return;
                }
            }

            var result = await sessionService.ValidateSessionAsync(sessionCookie, csrfToken);

            if (result.IsValid && result.UserId.HasValue)
            {
                // Load user and build ClaimsPrincipal
                var db = context.RequestServices.GetRequiredService<PlatformDbContext>();
                var user = await db.Users.FirstOrDefaultAsync(u => u.Id == result.UserId.Value);

                if (user is not null && user.IsActive)
                {
                    var membership = await db.OrganizationMembers
                        .FirstOrDefaultAsync(m => m.UserId == user.Id);

                    var claims = new List<Claim>
                    {
                        new(ClaimTypes.NameIdentifier, user.Id.ToString()),
                        new(ClaimTypes.Email, user.Email),
                        new(ClaimTypes.Name, user.FullName),
                    };

                    if (membership is not null)
                    {
                        claims.Add(new Claim("org_id", membership.OrganizationId.ToString()));
                        claims.Add(new Claim("org_role", membership.Role));
                        claims.Add(new Claim(ClaimTypes.Role, membership.Role));
                    }

                    var identity = new ClaimsIdentity(claims, "Session");
                    context.User = new ClaimsPrincipal(identity);

                    // Store session ID for potential logout
                    context.Items["SessionId"] = result.SessionId;
                }
            }
            else if (!result.IsValid && result.Error == "Invalid CSRF token")
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { error = "Invalid CSRF token" });
                return;
            }
            else if (!result.IsValid)
            {
                // Session cookie present but invalid/expired — reject instead of proceeding anonymously
                context.Response.StatusCode = 401;
                await context.Response.WriteAsJsonAsync(new { error = "Session expired or invalid. Please sign in again." });
                return;
            }
        }

        await _next(context);
    }
}
