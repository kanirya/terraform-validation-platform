using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

public class ApiTokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly PlatformDbContext _db;
    private const string TokenPrefix = "tfp_";

    public ApiTokenAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        PlatformDbContext db)
        : base(options, logger, encoder)
    {
        _db = db;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // Only handle tfp_ prefixed tokens
        var authHeader = Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrEmpty(authHeader)) return AuthenticateResult.NoResult();

        string? rawToken = null;
        if (authHeader.StartsWith("Bearer tfp_", StringComparison.Ordinal))
            rawToken = authHeader["Bearer ".Length..];
        else if (Request.Headers.TryGetValue("X-API-Key", out var apiKey) && apiKey.FirstOrDefault()?.StartsWith(TokenPrefix) == true)
            rawToken = apiKey.FirstOrDefault();

        if (string.IsNullOrEmpty(rawToken) || !rawToken.StartsWith(TokenPrefix))
            return AuthenticateResult.NoResult();

        // Hash the presented token
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant();

        // Look up in database
        var token = await _db.ApiTokens.FirstOrDefaultAsync(t => t.TokenHash == hash);

        if (token is null)
            return AuthenticateResult.Fail("Invalid API token");

        if (token.IsRevoked)
            return AuthenticateResult.Fail("Token has been revoked");

        if (token.ExpiresAt.HasValue && token.ExpiresAt.Value < DateTime.UtcNow)
            return AuthenticateResult.Fail("Token has expired");

        // Update last used timestamp
        token.LastUsedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        // Load the user who created the token
        var user = await _db.Users.FindAsync(token.CreatedByUserId);
        if (user is null || !user.IsActive)
            return AuthenticateResult.Fail("Token owner account is inactive");

        // Build claims
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new("sub", user.Id.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.FullName),
            new("token_id", token.Id.ToString()),
            new("token_scope", token.Scope ?? "read"),
            new("token_type", token.TokenType ?? "user"),
        };

        // Add org context
        if (token.OrganizationId.HasValue)
        {
            claims.Add(new Claim("org_id", token.OrganizationId.Value.ToString()));
            var membership = await _db.OrganizationMembers
                .FirstOrDefaultAsync(m => m.UserId == user.Id && m.OrganizationId == token.OrganizationId.Value);
            if (membership != null)
            {
                claims.Add(new Claim("org_role", membership.Role));
                claims.Add(new Claim(ClaimTypes.Role, membership.Role));
            }
        }
        else
        {
            // Default to first org membership
            var membership = await _db.OrganizationMembers.FirstOrDefaultAsync(m => m.UserId == user.Id);
            if (membership != null)
            {
                claims.Add(new Claim("org_id", membership.OrganizationId.ToString()));
                claims.Add(new Claim("org_role", membership.Role));
                claims.Add(new Claim(ClaimTypes.Role, membership.Role));
            }
        }

        var identity = new ClaimsIdentity(claims, "ApiToken");
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, "ApiToken");

        return AuthenticateResult.Success(ticket);
    }
}
