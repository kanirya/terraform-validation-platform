using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

public class SessionService : ISessionService
{
    private readonly PlatformDbContext _db;
    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<SessionService> _logger;
    private static readonly TimeSpan SessionDuration = TimeSpan.FromHours(8);
    private static readonly TimeSpan SlidingExpiration = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan SessionCacheTtl = TimeSpan.FromSeconds(30);
    private const string SessionCachePrefix = "session:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public SessionService(PlatformDbContext db, IConnectionMultiplexer redis, ILogger<SessionService> logger)
    {
        _db = db;
        _redis = redis;
        _logger = logger;
    }

    public async Task<SessionResult> CreateSessionAsync(Guid userId, string ipAddress, string userAgent, CancellationToken ct = default)
    {
        // Generate cryptographically secure session token
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        var tokenHash = HashToken(rawToken);
        var csrfToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        var session = new UserSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SessionToken = tokenHash,
            IpAddress = ipAddress,
            UserAgent = userAgent,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.Add(SessionDuration),
            LastActivityAt = DateTime.UtcNow,
            CsrfToken = csrfToken,
        };

        // Enforce max 5 concurrent sessions per user (like Teams)
        var activeSessions = await _db.Set<UserSession>()
            .Where(s => s.UserId == userId && !s.IsRevoked && s.ExpiresAt > DateTime.UtcNow)
            .OrderBy(s => s.LastActivityAt)
            .ToListAsync(ct);

        if (activeSessions.Count >= 5)
        {
            // Revoke oldest session
            var oldest = activeSessions.First();
            oldest.IsRevoked = true;
            oldest.RevokedAt = DateTime.UtcNow;
        }

        _db.Set<UserSession>().Add(session);
        await _db.SaveChangesAsync(ct);

        return new SessionResult(rawToken, csrfToken, session.ExpiresAt, session.Id);
    }

    public async Task<SessionValidationResult> ValidateSessionAsync(string sessionToken, string? csrfToken, CancellationToken ct = default)
    {
        var tokenHash = HashToken(sessionToken);

        // Try Redis cache first (avoids DB roundtrip)
        var cached = await TryGetCachedSessionAsync(tokenHash);
        if (cached is not null)
        {
            // CSRF validation still required for state-changing requests
            if (csrfToken is not null && cached.CsrfToken != csrfToken)
                return new SessionValidationResult(false, null, null, "Invalid CSRF token");

            if (cached.ExpiresAt < DateTime.UtcNow)
                return new SessionValidationResult(false, null, null, "Session expired");

            return new SessionValidationResult(true, cached.UserId, cached.SessionId, null);
        }

        // Cache miss — fall back to PostgreSQL
        var session = await _db.Set<UserSession>()
            .FirstOrDefaultAsync(s => s.SessionToken == tokenHash, ct);

        if (session is null)
            return new SessionValidationResult(false, null, null, "Invalid session");

        if (session.IsRevoked)
            return new SessionValidationResult(false, null, null, "Session revoked");

        if (session.ExpiresAt < DateTime.UtcNow)
            return new SessionValidationResult(false, null, null, "Session expired");

        // CSRF validation for state-changing requests (caller checks method)
        if (csrfToken is not null && session.CsrfToken != csrfToken)
            return new SessionValidationResult(false, null, null, "Invalid CSRF token");

        // Sliding expiration - extend session on activity
        if (DateTime.UtcNow - session.LastActivityAt > SlidingExpiration)
        {
            session.LastActivityAt = DateTime.UtcNow;
            session.ExpiresAt = DateTime.UtcNow.Add(SessionDuration);
            await _db.SaveChangesAsync(ct);
        }

        // Cache the validated session in Redis (30s TTL)
        await TryCacheSessionAsync(tokenHash, new CachedSessionData
        {
            UserId = session.UserId,
            SessionId = session.Id,
            ExpiresAt = session.ExpiresAt,
            CsrfToken = session.CsrfToken ?? string.Empty
        });

        return new SessionValidationResult(true, session.UserId, session.Id, null);
    }

    public async Task RevokeSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var session = await _db.Set<UserSession>().FindAsync([sessionId], ct);
        if (session is not null)
        {
            session.IsRevoked = true;
            session.RevokedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);

            // Invalidate Redis cache for this session
            await TryDeleteCachedSessionAsync(session.SessionToken);
        }
    }

    public async Task RevokeAllUserSessionsAsync(Guid userId, CancellationToken ct = default)
    {
        var sessions = await _db.Set<UserSession>()
            .Where(s => s.UserId == userId && !s.IsRevoked)
            .ToListAsync(ct);

        foreach (var s in sessions)
        {
            s.IsRevoked = true;
            s.RevokedAt = DateTime.UtcNow;

            // Invalidate Redis cache for each session
            await TryDeleteCachedSessionAsync(s.SessionToken);
        }

        await _db.SaveChangesAsync(ct);
    }

    public async Task RefreshSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var session = await _db.Set<UserSession>().FindAsync([sessionId], ct);
        if (session is not null && !session.IsRevoked && session.ExpiresAt > DateTime.UtcNow)
        {
            session.LastActivityAt = DateTime.UtcNow;
            session.ExpiresAt = DateTime.UtcNow.Add(SessionDuration);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task CleanExpiredSessionsAsync(CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-1);
        var expired = await _db.Set<UserSession>()
            .Where(s => s.ExpiresAt < cutoff || (s.IsRevoked && s.RevokedAt < cutoff))
            .ToListAsync(ct);

        _db.Set<UserSession>().RemoveRange(expired);
        await _db.SaveChangesAsync(ct);
    }

    private static string HashToken(string token)
        => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // -----------------------------------------------------------------------
    // Redis session cache helpers (graceful degradation on failure)
    // -----------------------------------------------------------------------

    private async Task<CachedSessionData?> TryGetCachedSessionAsync(string tokenHash)
    {
        try
        {
            var db = _redis.GetDatabase();
            var value = await db.StringGetAsync($"{SessionCachePrefix}{tokenHash}");
            if (value.IsNullOrEmpty)
                return null;

            return JsonSerializer.Deserialize<CachedSessionData>((string)value!, JsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis session cache read failed, falling back to database");
            return null;
        }
    }

    private async Task TryCacheSessionAsync(string tokenHash, CachedSessionData data)
    {
        try
        {
            var db = _redis.GetDatabase();
            var json = JsonSerializer.Serialize(data, JsonOptions);
            await db.StringSetAsync($"{SessionCachePrefix}{tokenHash}", json, SessionCacheTtl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis session cache write failed, session will be validated from database on next request");
        }
    }

    private async Task TryDeleteCachedSessionAsync(string tokenHash)
    {
        try
        {
            var db = _redis.GetDatabase();
            await db.KeyDeleteAsync($"{SessionCachePrefix}{tokenHash}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis session cache delete failed, entry will expire via TTL");
        }
    }

    /// <summary>
    /// Minimal session data cached in Redis to avoid PostgreSQL roundtrip on every authenticated request.
    /// </summary>
    private sealed class CachedSessionData
    {
        public Guid UserId { get; init; }
        public Guid SessionId { get; init; }
        public DateTime ExpiresAt { get; init; }
        public string CsrfToken { get; init; } = string.Empty;
    }
}
