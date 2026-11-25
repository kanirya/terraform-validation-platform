using TerraformValidation.Application.Security;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// The result of resolving a presented share-link token: the access decision plus the design and
/// organization the link targets when access is granted.
/// </summary>
/// <param name="Access">The evaluated access result (grant/deny, conferred role).</param>
/// <param name="DesignId">The design the link targets, or <c>null</c> when access is denied.</param>
/// <param name="OrganizationId">The owning organization, or <c>null</c> when access is denied.</param>
public sealed record ShareLinkResolution(
    ShareLinkAccessResult Access,
    Guid? DesignId,
    Guid? OrganizationId);

/// <summary>
/// Manages share links for Designs (Requirements 21.8–21.11, 27.3, 27.4): creating links with an
/// unguessable token and a configured role, revoking them, and resolving a presented token to an
/// access decision. Access evaluation logic lives in <see cref="ShareLinkPolicy"/>.
/// </summary>
public interface IShareLinkService
{
    /// <summary>
    /// Creates a share link granting <paramref name="role"/> (or view-only when
    /// <paramref name="publicReadOnly"/> is set) to recipients who open it, with an unguessable
    /// token and an optional expiry. (AC 21.8, 21.9, 21.11, 27.3)
    /// </summary>
    Task<ShareLink> CreateAsync(
        Guid designId,
        Guid organizationId,
        Guid createdBy,
        DesignRole role,
        bool publicReadOnly,
        DateTime? expiresAt,
        CancellationToken ct = default);

    /// <summary>
    /// Revokes a share link so that any recipient using it is immediately denied access. (AC 21.10)
    /// </summary>
    Task RevokeAsync(Guid shareLinkId, CancellationToken ct = default);

    /// <summary>Lists the share links for a design.</summary>
    Task<IReadOnlyList<ShareLink>> ListForDesignAsync(Guid designId, CancellationToken ct = default);

    /// <summary>
    /// Resolves a presented token to an access decision, applying token match, revocation, and expiry
    /// rules. Never discloses whether a link exists on denial. (AC 21.8–21.11, 27.4)
    /// </summary>
    Task<ShareLinkResolution> ResolveAsync(string presentedToken, CancellationToken ct = default);
}
