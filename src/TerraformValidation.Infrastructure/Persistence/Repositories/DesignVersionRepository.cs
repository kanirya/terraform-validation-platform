using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public sealed class DesignVersionRepository : IDesignVersionRepository
{
    private readonly PlatformDbContext _db;
    private readonly ILogger<DesignVersionRepository> _logger;

    public DesignVersionRepository(PlatformDbContext db, ILogger<DesignVersionRepository> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DesignVersion> AddAsync(DesignVersion version, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(version, nameof(version));

        _logger.LogDebug("Recording design version {VersionId} for design {DesignId} (autosave={IsAutosave})",
            version.Id, version.DesignId, version.IsAutosave);

        _db.Set<DesignVersion>().Add(version);
        await _db.SaveChangesAsync(ct);

        return version;
    }

    public async Task<DesignVersion?> GetByIdAsync(Guid versionId, CancellationToken ct = default)
    {
        return await _db.Set<DesignVersion>()
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == versionId, ct);
    }

    public async Task<DesignVersion?> GetLatestAsync(Guid designId, CancellationToken ct = default)
    {
        return await _db.Set<DesignVersion>()
            .AsNoTracking()
            .Where(v => v.DesignId == designId)
            .OrderByDescending(v => v.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<List<DesignVersion>> GetHistoryAsync(Guid designId, CancellationToken ct = default)
    {
        return await _db.Set<DesignVersion>()
            .AsNoTracking()
            .Where(v => v.DesignId == designId)
            .OrderByDescending(v => v.CreatedAt)
            .ToListAsync(ct);
    }
}
