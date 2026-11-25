using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public sealed class ShareLinkRepository : IShareLinkRepository
{
    private readonly PlatformDbContext _db;
    private readonly ILogger<ShareLinkRepository> _logger;

    public ShareLinkRepository(PlatformDbContext db, ILogger<ShareLinkRepository> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ShareLink?> GetByIdAsync(Guid shareLinkId, CancellationToken ct = default)
        => await _db.Set<ShareLink>().FirstOrDefaultAsync(l => l.Id == shareLinkId, ct);

    public async Task<ShareLink?> GetByTokenAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(token))
            return null;

        // The token column is uniquely indexed; the exact match is an index seek.
        return await _db.Set<ShareLink>()
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.Token == token, ct);
    }

    public async Task<List<ShareLink>> GetByDesignAsync(Guid designId, CancellationToken ct = default)
        => await _db.Set<ShareLink>()
            .AsNoTracking()
            .Where(l => l.DesignId == designId)
            .OrderByDescending(l => l.CreatedAt)
            .ToListAsync(ct);

    public async Task<ShareLink> AddAsync(ShareLink shareLink, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(shareLink);

        _db.Set<ShareLink>().Add(shareLink);
        await _db.SaveChangesAsync(ct);

        _logger.LogDebug("Created share link {ShareLinkId} for design {DesignId}", shareLink.Id, shareLink.DesignId);
        return shareLink;
    }

    public async Task UpdateAsync(ShareLink shareLink, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(shareLink);

        _db.Set<ShareLink>().Update(shareLink);
        await _db.SaveChangesAsync(ct);

        _logger.LogDebug("Updated share link {ShareLinkId}", shareLink.Id);
    }
}
