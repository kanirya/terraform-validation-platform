using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IAuthService
{
    Task<(AppUser? user, string? error)> RegisterAsync(string email, string password, string fullName, CancellationToken ct = default);
    Task<(AppUser? user, string? error)> LoginAsync(string email, string password, CancellationToken ct = default);

    /// <summary>
    /// Provisions a platform user originating from an SSO identity provider. This is the single,
    /// canonical user-creation entry point for SSO auto-provisioning so that provisioned accounts
    /// are consistent with users created through the standard registration flow: the email is
    /// normalized, the account is created without a local password (authentication is delegated to
    /// the identity provider), and the user is attached to the supplied organization with the
    /// given default role. Returns the created user.
    /// </summary>
    Task<AppUser> ProvisionSsoUserAsync(string email, string? firstName, string? lastName, Guid organizationId, string defaultRole, CancellationToken ct = default);
    Task<(Organization? org, AppUser? user, string? error)> CreateOrganizationAsync(
        string orgName, string slug, string email, string password, string fullName, CancellationToken ct = default);
    string GenerateToken(AppUser user, string? orgId = null, string? orgRole = null);
    Task<(string token, RefreshToken entity)> GenerateRefreshTokenAsync(Guid userId, CancellationToken ct = default);
    Task<(AppUser? user, string? newAccessToken, string? newRefreshToken, string? error)> RefreshTokenAsync(string refreshToken, CancellationToken ct = default);
    Task RevokeUserTokensAsync(Guid userId, CancellationToken ct = default);
    Task<List<object>> GetUserOrgsAsync(Guid userId, CancellationToken ct = default);
}
