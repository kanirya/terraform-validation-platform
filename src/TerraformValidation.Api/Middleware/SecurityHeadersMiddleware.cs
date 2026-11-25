namespace TerraformValidation.Api.Middleware;

/// <summary>
/// Adds security headers to all responses (OWASP recommended).
/// </summary>
public class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;

    public SecurityHeadersMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;

        // Prevent clickjacking
        headers["X-Frame-Options"] = "DENY";

        // Prevent MIME type sniffing
        headers["X-Content-Type-Options"] = "nosniff";

        // Referrer policy - don't leak URLs to third parties
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";

        // Permissions policy - restrict browser features
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";

        // Strict Transport Security (force HTTPS for 1 year)
        headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains; preload";

        // Prevent XSS (legacy, but still useful for older browsers)
        headers["X-XSS-Protection"] = "1; mode=block";

        // Cache control for API responses
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            headers["Pragma"] = "no-cache";
        }

        await _next(context);
    }
}
