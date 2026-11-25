namespace TerraformValidation.Api.Extensions;

/// <summary>
/// Extensions for managing secure httpOnly session cookies.
/// Uses __Host- prefix for maximum cookie security (requires Secure, Path=/, no Domain).
/// </summary>
public static class SessionCookieExtensions
{
    private const string SessionCookieName = "__Host-Session";
    private const string CsrfCookieName = "XSRF-TOKEN"; // Readable by JS for inclusion in headers

    /// <summary>
    /// Sets the httpOnly secure session cookie and the CSRF token cookie.
    /// </summary>
    public static void SetSessionCookies(this HttpResponse response, string sessionToken, string csrfToken, DateTime expiresAt)
    {
        // Session cookie: httpOnly, Secure, SameSite=Strict, __Host- prefix
        response.Cookies.Append(SessionCookieName, sessionToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = expiresAt,
            IsEssential = true,
        });

        // CSRF token cookie: NOT httpOnly (JS needs to read it), Secure, SameSite=Strict
        response.Cookies.Append(CsrfCookieName, csrfToken, new CookieOptions
        {
            HttpOnly = false, // Must be readable by frontend JS
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = expiresAt,
            IsEssential = true,
        });
    }

    /// <summary>
    /// Clears both session and CSRF cookies (logout).
    /// </summary>
    public static void ClearSessionCookies(this HttpResponse response)
    {
        response.Cookies.Delete(SessionCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
        });

        response.Cookies.Delete(CsrfCookieName, new CookieOptions
        {
            HttpOnly = false,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
        });
    }
}
