using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Api.Extensions;
using System.Security.Claims;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
[EnableRateLimiting("auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _auth;
    private readonly PlatformDbContext _db;
    private readonly ISessionService _sessions;
    private readonly ISecurityEventService _security;
    private readonly TwoFactorService _twoFactor;
    private readonly ISsoService _sso;
    private readonly ISsoConfigurationService _ssoConfig;
    private readonly IAuditLogger _auditLogger;

    public AuthController(IAuthService auth, PlatformDbContext db, ISessionService sessions, ISecurityEventService security, TwoFactorService twoFactor, ISsoService sso, ISsoConfigurationService ssoConfig, IAuditLogger auditLogger)
    {
        _auth = auth;
        _db = db;
        _sessions = sessions;
        _security = security;
        _twoFactor = twoFactor;
        _sso = sso;
        _ssoConfig = ssoConfig;
        _auditLogger = auditLogger;
    }

    // -----------------------------------------------------------------------
    // GET /api/v1/auth/sso/status?org={slug}
    // Public, unauthenticated probe used by the login page to decide whether to
    // offer the "Sign in with SSO" button for an organization (Req 18.2, 19.2).
    // Returns whether an SSO provider is configured AND enabled for the org, and
    // which protocol it uses. Never leaks whether the org itself exists beyond the
    // SSO-enabled signal.
    // -----------------------------------------------------------------------
    [HttpGet("sso/status")]
    [AllowAnonymous]
    public async Task<IActionResult> SsoStatus([FromQuery] string? org, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(org))
            return Ok(new { enabled = false, protocol = (string?)null });

        var orgId = await ResolveOrgIdBySlugAsync(org, ct);
        if (orgId is null)
            return Ok(new { enabled = false, protocol = (string?)null });

        var config = await _ssoConfig.GetConfigurationAsync(orgId.Value, redactSecrets: true, ct);
        if (config is null || !config.Enabled)
            return Ok(new { enabled = false, protocol = (string?)null });

        return Ok(new { enabled = true, protocol = config.Protocol });
    }

    // -----------------------------------------------------------------------
    // GET /api/v1/auth/sso/login?org={slug}
    // Public, unauthenticated entry point that initiates the SAML or OIDC login
    // flow for the organization's configured provider and redirects the browser to
    // the identity provider (Req 18.2, 19.2).
    // -----------------------------------------------------------------------
    [HttpGet("sso/login")]
    [AllowAnonymous]
    public async Task<IActionResult> SsoLogin([FromQuery] string? org, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(org))
            return BadRequest(new { error = "Missing organization identifier" });

        var orgId = await ResolveOrgIdBySlugAsync(org, ct);
        if (orgId is null)
            return BadRequest(new { error = "SSO is not configured for this organization" });

        var config = await _ssoConfig.GetConfigurationAsync(orgId.Value, redactSecrets: true, ct);
        if (config is null || !config.Enabled)
            return BadRequest(new { error = "SSO is not configured for this organization" });

        try
        {
            var redirectUrl = config.Protocol == "oidc"
                ? await _sso.InitiateOidcLoginAsync(orgId.Value, ct)
                : await _sso.InitiateSamlLoginAsync(orgId.Value, ct);
            return Redirect(redirectUrl);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    private async Task<Guid?> ResolveOrgIdBySlugAsync(string slug, CancellationToken ct)
    {
        var normalized = slug.Trim().ToLowerInvariant();
        var org = await _db.Organizations
            .Where(o => o.Slug == normalized)
            .Select(o => new { o.Id })
            .FirstOrDefaultAsync(ct);
        return org?.Id;
    }

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<IActionResult> Register([FromBody] RegisterRequest req, CancellationToken ct)
    {
        var (user, error) = await _auth.RegisterAsync(req.Email, req.Password, req.FullName, ct);
        if (user is null) return BadRequest(new { error });
        var token = _auth.GenerateToken(user);
        var (refreshToken, _) = await _auth.GenerateRefreshTokenAsync(user.Id, ct);
        var orgs = await _auth.GetUserOrgsAsync(user.Id, ct);

        // Create secure session with httpOnly cookie
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var ua = HttpContext.Request.Headers.UserAgent.ToString();
        var session = await _sessions.CreateSessionAsync(user.Id, ip, ua, ct);
        Response.SetSessionCookies(session.SessionCookieValue, session.CsrfToken, session.ExpiresAt);

        return Ok(new { token, refreshToken, csrfToken = session.CsrfToken, user = new { user.Id, user.Email, user.FullName }, organizations = orgs });
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest req, CancellationToken ct)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var ua = HttpContext.Request.Headers.UserAgent.ToString();

        var (user, error) = await _auth.LoginAsync(req.Email, req.Password, ct);
        if (user is null)
        {
            // Log failed login attempt
            var failedUser = await _db.Users.FirstOrDefaultAsync(u => u.Email == req.Email.ToLowerInvariant().Trim(), ct);
            if (failedUser is not null)
                await _security.LogEventAsync(failedUser.Id, "failed_login", ip, ua, $"email={req.Email}", "warning", ct);
            return Unauthorized(new { error });
        }

        // 2FA challenge — check user setting + org enforcement
        var twoFactorRequired = await _twoFactor.IsRequiredAsync(user.Id, ct);

        // Org-level MFA enforcement: if any org the user belongs to requires 2FA, enforce it
        if (!twoFactorRequired)
        {
            var orgRequiresMfa = await _db.OrganizationMembers
                .Where(m => m.UserId == user.Id)
                .Join(_db.Organizations, m => m.OrganizationId, o => o.Id, (m, o) => o)
                .AnyAsync(o => o.Require2FA, ct);

            if (orgRequiresMfa)
            {
                var hasSetup = await _twoFactor.IsRequiredAsync(user.Id, ct);
                if (!hasSetup)
                {
                    // User must set up 2FA before logging in
                    return Ok(new { mfaSetupRequired = true, userId = user.Id, message = "Your organization requires two-factor authentication. Please set up 2FA to continue." });
                }
                twoFactorRequired = true;
            }
        }

        if (twoFactorRequired && string.IsNullOrEmpty(req.TotpCode) && string.IsNullOrEmpty(req.RecoveryCode))
        {
            return Ok(new { requires2FA = true, userId = user.Id, message = "Two-factor authentication required" });
        }

        if (twoFactorRequired)
        {
            bool codeValid = false;
            if (!string.IsNullOrEmpty(req.TotpCode))
                codeValid = await _twoFactor.ValidateTotpAsync(user.Id, req.TotpCode, ct);
            else if (!string.IsNullOrEmpty(req.RecoveryCode))
                codeValid = await _twoFactor.ValidateRecoveryCodeAsync(user.Id, req.RecoveryCode, ct);

            if (!codeValid)
            {
                await _security.LogEventAsync(user.Id, "failed_2fa", ip, ua, severity: "warning", ct: ct);
                return Unauthorized(new { error = "Invalid two-factor code", requires2FA = true });
            }
        }

        var membership = await _db.OrganizationMembers.FirstOrDefaultAsync(m => m.UserId == user.Id, ct);
        var token = _auth.GenerateToken(user, membership?.OrganizationId.ToString(), membership?.Role);
        var (refreshToken, _) = await _auth.GenerateRefreshTokenAsync(user.Id, ct);
        var orgs = await _auth.GetUserOrgsAsync(user.Id, ct);

        // Create secure session
        var session = await _sessions.CreateSessionAsync(user.Id, ip, ua, ct);
        Response.SetSessionCookies(session.SessionCookieValue, session.CsrfToken, session.ExpiresAt);

        // Log security event
        try
        {
            await _security.LogEventAsync(user.Id, "login", ip, ua, severity: "info", ct: ct);
        }
        catch { /* Don't fail login if event logging fails */ }

        // Auditable event: user login (Requirement 23.1). This endpoint is anonymous, so the entry
        // is populated directly from the authenticated user rather than request claims.
        await _auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow,
            UserId = user.Id.ToString(),
            ActorEmail = user.Email,
            Operation = "user.login",
            Outcome = "success",
            ResourceType = "user",
            ResourceId = user.Id.ToString(),
            OrganizationId = membership?.OrganizationId,
            IpAddress = ip
        }, ct);

        return Ok(new { token, refreshToken, csrfToken = session.CsrfToken, user = new { user.Id, user.Email, user.FullName }, organizations = orgs });
    }

    [HttpPost("organizations")]
    [AllowAnonymous]
    public async Task<IActionResult> CreateOrganization([FromBody] CreateOrgRequest req, CancellationToken ct)
    {
        var (org, user, error) = await _auth.CreateOrganizationAsync(req.OrgName, req.Slug, req.Email, req.Password, req.FullName, ct);
        if (org is null || user is null) return BadRequest(new { error });
        var token = _auth.GenerateToken(user, org.Id.ToString(), "admin");
        var (refreshToken, _) = await _auth.GenerateRefreshTokenAsync(user.Id, ct);
        var orgs = await _auth.GetUserOrgsAsync(user.Id, ct);

        // Sign the new admin in, like register and login do. Without the session cookie the browser
        // was sent back to the login page on the first request after sign-up.
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var ua = HttpContext.Request.Headers.UserAgent.ToString();
        var session = await _sessions.CreateSessionAsync(user.Id, ip, ua, ct);
        Response.SetSessionCookies(session.SessionCookieValue, session.CsrfToken, session.ExpiresAt);

        try { await _security.LogEventAsync(user.Id, "login", ip, ua, "organization created", "info", ct); }
        catch { /* don't fail sign-up if event logging fails */ }
        await _auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow,
            UserId = user.Id.ToString(),
            ActorEmail = user.Email,
            Operation = "organization.created",
            Outcome = "success",
            ResourceType = "organization",
            ResourceId = org.Id.ToString(),
            OrganizationId = org.Id,
            IpAddress = ip
        }, ct);

        return Ok(new
        {
            token,
            refreshToken,
            csrfToken = session.CsrfToken,
            user = new { user.Id, user.Email, user.FullName },
            organization = new { org.Id, org.Name, org.Slug },
            organizations = orgs,
        });
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IActionResult> RefreshToken([FromBody] RefreshTokenRequest req, CancellationToken ct)
    {
        var (user, accessToken, newRefreshToken, error) = await _auth.RefreshTokenAsync(req.RefreshToken, ct);
        if (user is null) return Unauthorized(new { error });
        var orgs = await _auth.GetUserOrgsAsync(user.Id, ct);
        return Ok(new { token = accessToken, refreshToken = newRefreshToken, user = new { user.Id, user.Email, user.FullName }, organizations = orgs });
    }

    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var userId = GetUserId();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var ua = HttpContext.Request.Headers.UserAgent.ToString();

        if (userId is not null)
        {
            await _auth.RevokeUserTokensAsync(userId.Value, ct);
            await _security.LogEventAsync(userId.Value, "logout", ip, ua, severity: "info", ct: ct);
        }

        // Also revoke specific session if available
        if (HttpContext.Items["SessionId"] is Guid sessionId)
            await _sessions.RevokeSessionAsync(sessionId, ct);

        Response.ClearSessionCookies();
        return Ok(new { message = "Logged out" });
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> GetCurrentUser(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var user = await _db.Users.FindAsync(new object[] { userId.Value }, ct);
        if (user is null) return Unauthorized();
        var orgs = await _auth.GetUserOrgsAsync(userId.Value, ct);
        return Ok(new { user = new { user.Id, user.Email, user.FullName, user.AvatarUrl, user.LastLoginAt }, organizations = orgs });
    }

    [HttpPut("profile")]
    [Authorize]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var user = await _db.Users.FindAsync(new object[] { userId.Value }, ct);
        if (user is null) return Unauthorized();
        if (req.FullName is not null) user.FullName = req.FullName.Trim();
        if (req.AvatarUrl is not null) user.AvatarUrl = req.AvatarUrl;
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { user.Id, user.Email, user.FullName, user.AvatarUrl });
    }

    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var user = await _db.Users.FindAsync(new object[] { userId.Value }, ct);
        if (user is null) return Unauthorized();
        if (!BCrypt.Net.BCrypt.Verify(req.CurrentPassword, user.PasswordHash))
            return BadRequest(new { error = "Current password is incorrect" });
        if (!TerraformValidation.Domain.ValueObjects.PasswordValidator.IsValid(req.NewPassword))
            return BadRequest(new { error = "New password must be at least 8 characters with uppercase, lowercase, and a digit" });
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword, workFactor: 12);
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        // SECURITY: Invalidate all sessions and tokens on password change
        await _sessions.RevokeAllUserSessionsAsync(userId.Value, ct);
        await _auth.RevokeUserTokensAsync(userId.Value, ct);
        await _security.LogEventAsync(userId.Value, "password_change", HttpContext.Connection.RemoteIpAddress?.ToString(), HttpContext.Request.Headers.UserAgent.ToString(), severity: "critical", ct: ct);
        Response.ClearSessionCookies();

        return Ok(new { message = "Password changed. All sessions invalidated — please log in again." });
    }

    [HttpGet("my-access")]
    [Authorize]
    public async Task<IActionResult> GetMyAccess(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var orgId = HttpContext.Items["OrgId"] as string;
        Guid orgGuid;
        if (Guid.TryParse(orgId, out orgGuid))
        {
            // Use org from header
        }
        else
        {
            // Fall back to first org membership
            var firstMembership = await _db.OrganizationMembers.FirstOrDefaultAsync(m => m.UserId == userId.Value, ct);
            if (firstMembership is null) return Ok(new { isOrgAdmin = false, teams = Array.Empty<object>(), workspaces = Array.Empty<object>() });
            orgGuid = firstMembership.OrganizationId;
        }

        var orgMember = await _db.OrganizationMembers.FirstOrDefaultAsync(m => m.UserId == userId.Value && m.OrganizationId == orgGuid, ct);
        var isOrgAdmin = orgMember?.Role == "admin";

        // Get team memberships within this org
        var teams = await _db.TeamMembers
            .Where(tm => tm.UserId == userId.Value)
            .Join(_db.Teams.Where(t => t.OrganizationId == orgGuid), tm => tm.TeamId, t => t.Id, (tm, t) => new { teamId = t.Id, teamName = t.Name, role = tm.Role })
            .ToListAsync(ct);

        // Compute effective workspace access
        var userTeamIds = teams.Select(t => t.teamId).ToList();

        var allAccess = await _db.Set<TeamWorkspaceAccess>()
            .Where(a => userTeamIds.Contains(a.TeamId))
            .Include(a => a.Workspace)
            .Include(a => a.Team)
            .ToListAsync(ct);

        var accessLevelOrder = new[] { "read", "plan", "write", "admin" };
        var workspaces = allAccess
            .GroupBy(a => a.WorkspaceId)
            .Select(g =>
            {
                var highest = g.Select(a => a.AccessLevel)
                    .OrderByDescending(l => Array.IndexOf(accessLevelOrder, l))
                    .First();
                return new
                {
                    workspaceId = g.Key,
                    workspaceName = g.First().Workspace.Name,
                    accessLevel = highest,
                    canPlan = g.Any(a => a.CanPlan),
                    canApply = g.Any(a => a.CanApply),
                    canDestroy = g.Any(a => a.CanDestroy),
                    canManageVariables = g.Any(a => a.CanManageVariables),
                    canManageSettings = g.Any(a => a.CanManageSettings),
                    canDelete = g.Any(a => a.CanDelete),
                    contributingTeams = g.Select(a => a.Team.Name).Distinct().ToList()
                };
            })
            .ToList();

        return Ok(new { isOrgAdmin, teams, workspaces });
    }

    [HttpGet("sessions")]
    [Authorize]
    public async Task<IActionResult> GetActiveSessions(CancellationToken ct)
    {
        var userId = Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var currentSessionId = HttpContext.Items["SessionId"] as Guid?;
        var sessions = await _db.Set<UserSession>()
            .Where(s => s.UserId == userId && !s.IsRevoked && s.ExpiresAt > DateTime.UtcNow)
            .OrderByDescending(s => s.LastActivityAt)
            .Select(s => new { s.Id, s.IpAddress, s.UserAgent, s.CreatedAt, s.LastActivityAt, s.ExpiresAt })
            .ToListAsync(ct);
        return Ok(sessions.Select(s => new { s.Id, s.IpAddress, s.UserAgent, s.CreatedAt, s.LastActivityAt, s.ExpiresAt, isCurrent = s.Id == currentSessionId }));
    }

    [HttpPost("sessions/{sessionId}/revoke")]
    [Authorize]
    public async Task<IActionResult> RevokeSession(Guid sessionId, CancellationToken ct)
    {
        var userId = Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var session = await _db.Set<UserSession>().FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, ct);
        if (session is null) return NotFound();
        await _sessions.RevokeSessionAsync(sessionId, ct);
        return Ok(new { message = "Session revoked" });
    }

    [HttpPost("sessions/revoke-all")]
    [Authorize]
    public async Task<IActionResult> RevokeAllOtherSessions(CancellationToken ct)
    {
        var userId = Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var currentSessionId = HttpContext.Items["SessionId"] as Guid?;
        var sessions = await _db.Set<UserSession>()
            .Where(s => s.UserId == userId && !s.IsRevoked && s.Id != currentSessionId)
            .ToListAsync(ct);
        foreach (var s in sessions) { s.IsRevoked = true; s.RevokedAt = DateTime.UtcNow; }
        await _db.SaveChangesAsync(ct);
        return Ok(new { revoked = sessions.Count });
    }

    [HttpGet("security-events")]
    [Authorize]
    public async Task<IActionResult> GetSecurityEvents(CancellationToken ct)
    {
        var userId = Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var events = await _db.Set<SecurityEvent>()
            .Where(e => e.UserId == userId)
            .OrderByDescending(e => e.Timestamp)
            .Take(50)
            .ToListAsync(ct);
        return Ok(events);
    }

    private Guid? GetUserId()
    {
        var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/auth/forgot-password
    // -----------------------------------------------------------------------
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest req, CancellationToken ct)
    {
        // Always return success to prevent email enumeration
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == req.Email.ToLowerInvariant(), ct);
        if (user is null)
            return Ok(new { message = "If an account exists with that email, a reset link has been sent." });

        // Invalidate any existing tokens
        var existing = _db.Set<PasswordResetToken>().Where(t => t.UserId == user.Id && !t.IsUsed);
        _db.Set<PasswordResetToken>().RemoveRange(existing);

        // Generate secure token
        var token = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');

        var resetToken = new PasswordResetToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Token = token,
            Email = user.Email,
            ExpiresAt = DateTime.UtcNow.AddHours(1),
            IsUsed = false,
            CreatedAt = DateTime.UtcNow,
        };
        _db.Set<PasswordResetToken>().Add(resetToken);
        await _db.SaveChangesAsync(ct);

        // In production, send email. For now, log and return token in dev mode.
        var isDev = HttpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment();
        var response = new { message = "If an account exists with that email, a reset link has been sent." };

        if (isDev)
            return Ok(new { message = response.message, resetToken = token, expiresAt = resetToken.ExpiresAt });

        return Ok(response);
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/auth/reset-password
    // -----------------------------------------------------------------------
    [HttpPost("reset-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest req, CancellationToken ct)
    {
        var resetToken = await _db.Set<PasswordResetToken>()
            .FirstOrDefaultAsync(t => t.Token == req.Token && !t.IsUsed, ct);

        if (resetToken is null)
            return BadRequest(new { error = "Invalid or expired reset token." });

        if (resetToken.ExpiresAt < DateTime.UtcNow)
            return BadRequest(new { error = "Reset token has expired. Please request a new one." });

        var user = await _db.Users.FindAsync([resetToken.UserId], ct);
        if (user is null)
            return BadRequest(new { error = "Account not found." });

        // Validate new password
        if (!TerraformValidation.Domain.ValueObjects.PasswordValidator.IsValid(req.NewPassword))
            return BadRequest(new { error = "Password must be at least 8 characters with uppercase, lowercase, and a digit." });

        // Update password
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        user.UpdatedAt = DateTime.UtcNow;
        user.FailedLoginCount = 0;
        user.LockedUntil = null;

        // Mark token as used
        resetToken.IsUsed = true;

        await _db.SaveChangesAsync(ct);

        await _security.LogEventAsync(user.Id, "password_reset", HttpContext.Connection.RemoteIpAddress?.ToString(), HttpContext.Request.Headers.UserAgent.ToString(), "Password reset via forgot-password flow", "info", ct);

        return Ok(new { message = "Password has been reset successfully. You can now sign in." });
    }

    // -----------------------------------------------------------------------
    // POST /api/v1/auth/validate-reset-token
    // -----------------------------------------------------------------------
    [HttpPost("validate-reset-token")]
    [AllowAnonymous]
    public async Task<IActionResult> ValidateResetToken([FromBody] ValidateTokenRequest req, CancellationToken ct)
    {
        var token = await _db.Set<PasswordResetToken>()
            .FirstOrDefaultAsync(t => t.Token == req.Token && !t.IsUsed && t.ExpiresAt > DateTime.UtcNow, ct);

        return Ok(new { valid = token is not null, email = token?.Email });
    }
}

public record RegisterRequest([Required, EmailAddress, StringLength(200)] string Email, [Required, MinLength(8), MaxLength(72)] string Password, [Required, StringLength(100, MinimumLength = 1)] string FullName);
public record LoginRequest([Required, EmailAddress] string Email, [Required] string Password, string? TotpCode = null, string? RecoveryCode = null);
public record CreateOrgRequest([Required, StringLength(100, MinimumLength = 2)] string OrgName, [Required, StringLength(50, MinimumLength = 3), RegularExpression(@"^[a-z0-9\-]+$")] string Slug, [Required, EmailAddress, StringLength(200)] string Email, [Required, MinLength(8), MaxLength(72)] string Password, [Required, StringLength(100, MinimumLength = 1)] string FullName);
public record RefreshTokenRequest([Required] string RefreshToken);
public record UpdateProfileRequest(string? FullName = null, string? AvatarUrl = null);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public record ForgotPasswordRequest([Required, EmailAddress] string Email);
public record ResetPasswordRequest([Required] string Token, [Required, MinLength(8), MaxLength(72)] string NewPassword);
public record ValidateTokenRequest([Required] string Token);
