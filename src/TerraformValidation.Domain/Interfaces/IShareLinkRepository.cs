using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

/// <summary>
/// Persistence gateway for <see cref="ShareLink"/> records. Token lookups are global (a link is
/// resolved before any org context is established for unauthenticated recipients); all other reads
/// and writes are org-scoped by the ambient RLS session (Requirements 21.8–21.11, 27.3, 27.4).
/// </summary>
public interface IShareLinkRepository
{
    /// <summary>Fetches a share link by its id, or <c>null</c> when none exists.</summary>
    Task<ShareLink?> GetByIdAsync(Guid shareLinkId, CancellationToken ct = default);

    /// <summary>
    /// Fetches a share link by its token, or <c>null</c> when no link matches. Used to resolve link
    /// access, including for unauthenticated public read-only recipients.
    /// </summary>
    Task<ShareLink?> GetByTokenAsync(string token, CancellationToken ct = default);

    /// <summary>Lists all share links for a design.</summary>
    Task<List<ShareLink>> GetByDesignAsync(Guid designId, CancellationToken ct = default);

    /// <summary>Persists a new share link and returns the stored entity.</summary>
    Task<ShareLink> AddAsync(ShareLink shareLink, CancellationToken ct = default);

    /// <summary>Persists changes to an existing share link (e.g. revocation).</summary>
    Task UpdateAsync(ShareLink shareLink, CancellationToken ct = default);
}
