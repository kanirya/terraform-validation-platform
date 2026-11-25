using System.Security.Cryptography;
using System.Text;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Security;

/// <summary>Why a share-link access attempt was denied.</summary>
public enum ShareLinkDenyReason
{
    /// <summary>Access was granted; no denial.</summary>
    None,

    /// <summary>The presented token did not match the link's token, or no link was found. (AC 27.4)</summary>
    InvalidToken,

    /// <summary>The link has been revoked. (AC 21.10, 27.4)</summary>
    Revoked,

    /// <summary>The link's expiry time has passed. (AC 21.11, 27.4)</summary>
    Expired,
}

/// <summary>
/// The outcome of evaluating a share-link access attempt.
/// </summary>
/// <param name="Granted">True iff access is granted.</param>
/// <param name="Role">
/// The role conferred when granted; <c>null</c> when denied. A public read-only link confers exactly
/// <see cref="DesignRole.Viewer"/>. (AC 21.8, 21.9, 27.3)
/// </param>
/// <param name="ViewOnly">
/// True when the granted access is view-only (no edit or comment), i.e. a public read-only link or a
/// viewer-role link. (AC 21.9)
/// </param>
/// <param name="DenyReason">The reason for denial, or <see cref="ShareLinkDenyReason.None"/> when granted.</param>
public sealed record ShareLinkAccessResult(
    bool Granted,
    DesignRole? Role,
    bool ViewOnly,
    ShareLinkDenyReason DenyReason)
{
    /// <summary>Builds a denial result for the given reason.</summary>
    public static ShareLinkAccessResult Deny(ShareLinkDenyReason reason)
        => new(false, null, false, reason);
}

/// <summary>
/// Pure share-link evaluation and token generation (Requirements 21.8–21.11, 27.3, 27.4).
///
/// <para>
/// A share link grants access iff the presented token matches the stored token, the link has not
/// been revoked, and (when an expiry is configured) the current time is before that expiry. A
/// granted link confers exactly its configured role; a public read-only link confers view access
/// only, never edit or comment. Token comparison is constant-time to avoid leaking token bytes via
/// timing, and generated tokens are 256 bits of cryptographically secure randomness — unguessable.
/// </para>
///
/// <para><see cref="Evaluate"/> is deterministic and I/O-free, so it is validated by property tests
/// (Design Property 45).</para>
/// </summary>
public static class ShareLinkPolicy
{
    /// <summary>Number of random bytes in a generated token (256 bits). (AC 27.3)</summary>
    public const int TokenByteLength = 32;

    /// <summary>
    /// Evaluates an access attempt against a share link at a point in time.
    /// </summary>
    /// <param name="link">The stored link, or <c>null</c> when no link matched the token.</param>
    /// <param name="presentedToken">The token presented by the requester.</param>
    /// <param name="nowUtc">The current UTC time used for the expiry comparison.</param>
    public static ShareLinkAccessResult Evaluate(ShareLink? link, string? presentedToken, DateTime nowUtc)
    {
        // Invalid/absent token — never disclose whether a link exists. (AC 27.4)
        if (link is null || string.IsNullOrEmpty(presentedToken) || !TokensEqual(presentedToken, link.Token))
            return ShareLinkAccessResult.Deny(ShareLinkDenyReason.InvalidToken);

        // Revocation takes effect immediately. (AC 21.10, 27.4)
        if (link.Revoked)
            return ShareLinkAccessResult.Deny(ShareLinkDenyReason.Revoked);

        // Expiry: access is denied at or after the expiry instant. (AC 21.11, 27.4)
        if (link.ExpiresAt is { } expiresAt && nowUtc >= expiresAt)
            return ShareLinkAccessResult.Deny(ShareLinkDenyReason.Expired);

        // A public read-only link confers view access only. (AC 21.9)
        if (link.PublicReadOnly)
            return new ShareLinkAccessResult(true, DesignRole.Viewer, ViewOnly: true, ShareLinkDenyReason.None);

        // Otherwise the link confers exactly its configured role. (AC 21.8, 27.3)
        var viewOnly = link.Role == DesignRole.Viewer;
        return new ShareLinkAccessResult(true, link.Role, viewOnly, ShareLinkDenyReason.None);
    }

    /// <summary>
    /// Generates a new unguessable link token: 256 bits of cryptographically secure randomness,
    /// URL-safe base64 encoded (AC 27.3).
    /// </summary>
    public static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(TokenByteLength);
        return ToUrlSafeBase64(bytes);
    }

    /// <summary>
    /// Constant-time comparison of two tokens. Runs in time independent of where the strings first
    /// differ so that an attacker cannot recover a token byte-by-byte via timing.
    /// </summary>
    public static bool TokensEqual(string presented, string stored)
    {
        ArgumentNullException.ThrowIfNull(presented);
        ArgumentNullException.ThrowIfNull(stored);

        var a = Encoding.UTF8.GetBytes(presented);
        var b = Encoding.UTF8.GetBytes(stored);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string ToUrlSafeBase64(byte[] bytes)
        => Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
}
