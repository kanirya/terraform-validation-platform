using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository over the <c>plugin_installations</c> table. Shares the scoped
/// <see cref="PlatformDbContext"/> so reads and writes participate in the ambient unit of work and
/// the org-scoped RLS session that keeps installations isolated per organization
/// (Requirements 16.7, 16.8).
/// </summary>
public sealed class PluginInstallationRepository : IPluginInstallationRepository
{
    private readonly PlatformDbContext _db;

    public PluginInstallationRepository(PlatformDbContext db)
        => _db = db ?? throw new ArgumentNullException(nameof(db));

    public Task<PluginInstallation?> GetByIdAsync(Guid installationId, CancellationToken ct = default)
        => _db.PluginInstallations.FirstOrDefaultAsync(p => p.Id == installationId, ct);

    public Task<PluginInstallation?> FindByMarketplaceIdAsync(Guid orgId, string marketplaceId, CancellationToken ct = default)
        => _db.PluginInstallations.FirstOrDefaultAsync(
            p => p.OrganizationId == orgId && p.MarketplaceId == marketplaceId, ct);

    public Task<List<PluginInstallation>> ListByOrgAsync(Guid orgId, CancellationToken ct = default)
        => _db.PluginInstallations
            .AsNoTracking()
            .Where(p => p.OrganizationId == orgId)
            .OrderBy(p => p.InstalledAt)
            .ToListAsync(ct);

    public async Task<PluginInstallation> AddAsync(PluginInstallation installation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(installation);
        _db.PluginInstallations.Add(installation);
        await _db.SaveChangesAsync(ct);
        return installation;
    }

    public async Task RemoveAsync(PluginInstallation installation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(installation);
        _db.PluginInstallations.Remove(installation);
        await _db.SaveChangesAsync(ct);
    }
}
