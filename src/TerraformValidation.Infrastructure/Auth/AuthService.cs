using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

public class AuthService : IAuthService
{
    private readonly PlatformDbContext _db;
    private readonly string _jwtSecret;
    private readonly string _issuer;

    public AuthService(PlatformDbContext db, string jwtSecret, string issuer = "terraform-platform")
    {
        _db = db;
        _jwtSecret = jwtSecret;
        _issuer = issuer;
    }

    // --- Registration (prevents email enumeration) ---
    public async Task<(AppUser? user, string? error)> RegisterAsync(string email, string password, string fullName, CancellationToken ct = default)
    {
        if (!PasswordValidator.IsValid(password))
            return (null, "Password must be at least 8 characters with uppercase, lowercase, and a digit");

        if (await _db.Users.AnyAsync(u => u.Email == email.ToLowerInvariant().Trim(), ct))
            return (null, "Registration could not be completed. If this email is already in use, please use the login page.");

        var user = new AppUser
        {
            Id = Guid.NewGuid(),
            Email = email.ToLowerInvariant().Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 12),
            FullName = fullName.Trim(),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        return (user, null);
    }

    // --- SSO Auto-Provisioning ---
    // Canonical creation path for SSO-provisioned users (Req 20.1, 20.2, 20.5). Mirrors the user
    // shape produced by RegisterAsync/CreateOrganizationAsync so provisioned accounts are
    // indistinguishable from normally-created accounts, except that they carry no local password
    // (SSO users authenticate through their identity provider). The caller (SsoService) is
    // responsible for matching existing accounts by email; this method only creates new ones.
    public async Task<AppUser> ProvisionSsoUserAsync(string email, string? firstName, string? lastName, Guid organizationId, string defaultRole, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var user = new AppUser
        {
            Id = Guid.NewGuid(),
            Email = email.ToLowerInvariant().Trim(),
            PasswordHash = string.Empty, // SSO users have no local password
            FullName = $"{firstName ?? string.Empty} {lastName ?? string.Empty}".Trim(),
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
            LastLoginAt = now,
        };

        _db.Users.Add(user);
        _db.OrganizationMembers.Add(new OrganizationMember
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            UserId = user.Id,
            Role = string.IsNullOrWhiteSpace(defaultRole) ? "member" : defaultRole,
            JoinedAt = now,
        });

        await _db.SaveChangesAsync(ct);
        return user;
    }

    // --- Login (with account lockout) ---
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    public async Task<(AppUser? user, string? error)> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email.ToLowerInvariant().Trim(), ct);
        if (user is null) return (null, "Invalid email or password");
        if (!user.IsActive) return (null, "Invalid email or password");

        // Check account lockout
        if (user.LockedUntil.HasValue && user.LockedUntil > DateTime.UtcNow)
            return (null, $"Account is locked. Try again after {(user.LockedUntil.Value - DateTime.UtcNow).Minutes + 1} minutes.");

        // Reset failed attempts after lockout period expires
        if (user.LockedUntil.HasValue && user.LockedUntil <= DateTime.UtcNow)
        {
            user.FailedLoginCount = 0;
            user.LockedUntil = null;
        }

        if (!BCrypt.Net.BCrypt.Verify(password, user.PasswordHash))
        {
            // Increment failed attempts
            user.FailedLoginCount++;
            if (user.FailedLoginCount >= MaxFailedAttempts)
            {
                user.LockedUntil = DateTime.UtcNow.Add(LockoutDuration);
                await _db.SaveChangesAsync(ct);
                return (null, $"Account locked after {MaxFailedAttempts} failed attempts. Try again in {LockoutDuration.TotalMinutes} minutes.");
            }
            await _db.SaveChangesAsync(ct);
            return (null, "Invalid email or password");
        }

        // Reset lockout on successful login
        user.FailedLoginCount = 0;
        user.LockedUntil = null;
        user.LastLoginAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return (user, null);
    }

    // --- Organization Creation (atomic) ---
    public async Task<(Organization? org, AppUser? user, string? error)> CreateOrganizationAsync(
        string orgName, string slug, string email, string password, string fullName, CancellationToken ct = default)
    {
        if (!SlugValidator.IsValid(slug))
            return (null, null, "Slug must be 3-50 lowercase alphanumeric characters and hyphens, not starting/ending with hyphen");
        if (!PasswordValidator.IsValid(password))
            return (null, null, "Password must be at least 8 characters with uppercase, lowercase, and a digit");
        if (await _db.Organizations.AnyAsync(o => o.Slug == slug, ct))
            return (null, null, "Organization slug is already taken");
        if (await _db.Users.AnyAsync(u => u.Email == email.ToLowerInvariant().Trim(), ct))
            return (null, null, "Email is already registered");

        using var tx = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                Email = email.ToLowerInvariant().Trim(),
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(password, workFactor: 12),
                FullName = fullName.Trim(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            var org = new Organization
            {
                Id = Guid.NewGuid(),
                Name = orgName.Trim(),
                Slug = slug.ToLowerInvariant().Trim(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            var membership = new OrganizationMember
            {
                Id = Guid.NewGuid(),
                OrganizationId = org.Id,
                UserId = user.Id,
                Role = "admin",
                JoinedAt = DateTime.UtcNow,
            };

            _db.Users.Add(user);
            _db.Organizations.Add(org);
            _db.OrganizationMembers.Add(membership);
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return (org, user, null);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    // --- JWT Token Generation (1h expiry) ---
    public string GenerateToken(AppUser user, string? orgId = null, string? orgRole = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.FullName),
        };
        if (orgId is not null) claims.Add(new Claim("org_id", orgId));
        if (orgRole is not null)
        {
            claims.Add(new Claim("org_role", orgRole));
            claims.Add(new Claim(ClaimTypes.Role, orgRole));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _issuer, audience: _issuer,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    // --- Refresh Token ---
    public async Task<(string token, RefreshToken entity)> GenerateRefreshTokenAsync(Guid userId, CancellationToken ct = default)
    {
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        var tokenHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

        var entity = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = tokenHash,
            ExpiresAt = DateTime.UtcNow.AddDays(7),
            CreatedAt = DateTime.UtcNow,
        };

        _db.RefreshTokens.Add(entity);
        await _db.SaveChangesAsync(ct);
        return (rawToken, entity);
    }

    public async Task<(AppUser? user, string? newAccessToken, string? newRefreshToken, string? error)> RefreshTokenAsync(string refreshToken, CancellationToken ct = default)
    {
        var tokenHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));
        var stored = await _db.RefreshTokens.Include(r => r.User).FirstOrDefaultAsync(r => r.TokenHash == tokenHash, ct);

        if (stored is null) return (null, null, null, "Invalid refresh token");
        if (stored.IsRevoked) return (null, null, null, "Token has been revoked");
        if (stored.ExpiresAt < DateTime.UtcNow) return (null, null, null, "Token has expired");
        if (!stored.User.IsActive) return (null, null, null, "Account is disabled");

        // Revoke old token
        stored.IsRevoked = true;
        stored.RevokedAt = DateTime.UtcNow;

        // Generate new pair
        var (newRawToken, newEntity) = await GenerateRefreshTokenAsync(stored.UserId, ct);
        stored.ReplacedByTokenHash = newEntity.TokenHash;

        // Get org membership for JWT claims
        var membership = await _db.OrganizationMembers.FirstOrDefaultAsync(m => m.UserId == stored.UserId, ct);
        var accessToken = GenerateToken(stored.User, membership?.OrganizationId.ToString(), membership?.Role);

        await _db.SaveChangesAsync(ct);
        return (stored.User, accessToken, newRawToken, null);
    }

    public async Task RevokeUserTokensAsync(Guid userId, CancellationToken ct = default)
    {
        var tokens = await _db.RefreshTokens.Where(r => r.UserId == userId && !r.IsRevoked).ToListAsync(ct);
        foreach (var t in tokens) { t.IsRevoked = true; t.RevokedAt = DateTime.UtcNow; }
        await _db.SaveChangesAsync(ct);
    }

    // --- Helpers ---
    public async Task<List<object>> GetUserOrgsAsync(Guid userId, CancellationToken ct = default)
    {
        return await _db.OrganizationMembers
            .Where(m => m.UserId == userId)
            .Include(m => m.Organization)
            .Select(m => (object)new { m.Organization.Id, m.Organization.Name, m.Organization.Slug, m.Role })
            .ToListAsync(ct);
    }
}
