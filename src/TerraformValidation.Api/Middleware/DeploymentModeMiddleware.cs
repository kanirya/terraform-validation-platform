using System.Security.Claims;

namespace TerraformValidation.Api.Middleware;

/// <summary>
/// In "local" mode, sets a synthetic admin identity so all endpoints work without JWT.
/// In "cloud" mode, passes through to the standard JWT middleware.
/// </summary>
public class DeploymentModeMiddleware
{
    private readonly RequestDelegate _next;
    private readonly string _mode;

    public DeploymentModeMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        _mode = configuration["Platform:DeploymentMode"] ?? "cloud";
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (_mode.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            // Only set synthetic identity if user has NO real JWT token
            var hasRealToken = context.User?.Identity?.IsAuthenticated == true
                && context.User.FindFirst("sub")?.Value != null;

            if (!hasRealToken)
            {
                var claims = new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "00000000-0000-0000-0000-000000000000"),
                    new Claim("sub", "00000000-0000-0000-0000-000000000000"),
                    new Claim("org_role", "admin"),
                    new Claim(ClaimTypes.Role, "admin"),
                    new Claim(ClaimTypes.Email, "local@localhost"),
                    new Claim(ClaimTypes.Name, "Local Admin"),
                };
                var identity = new ClaimsIdentity(claims, "LocalDev");
                context.User = new ClaimsPrincipal(identity);
            }
        }

        await _next(context);
    }
}
