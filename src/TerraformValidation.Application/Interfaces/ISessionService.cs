using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface ISessionService
{
    Task<SessionResult> CreateSessionAsync(Guid userId, string ipAddress, string userAgent, CancellationToken ct = default);
    Task<SessionValidationResult> ValidateSessionAsync(string sessionToken, string? csrfToken, CancellationToken ct = default);
    Task RevokeSessionAsync(Guid sessionId, CancellationToken ct = default);
    Task RevokeAllUserSessionsAsync(Guid userId, CancellationToken ct = default);
    Task RefreshSessionAsync(Guid sessionId, CancellationToken ct = default);
    Task CleanExpiredSessionsAsync(CancellationToken ct = default);
}

public record SessionResult(
    string SessionCookieValue,
    string CsrfToken,
    DateTime ExpiresAt,
    Guid SessionId);

public record SessionValidationResult(
    bool IsValid,
    Guid? UserId,
    Guid? SessionId,
    string? Error);
