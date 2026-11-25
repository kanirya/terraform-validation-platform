using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public sealed class PlanQuotaRepository : IPlanQuotaRepository
{
    private readonly PlatformDbContext _db;
    private readonly ILogger<PlanQuotaRepository> _logger;

    public PlanQuotaRepository(PlatformDbContext db, ILogger<PlanQuotaRepository> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<PlanQuota?> GetForOrganizationAsync(Guid organizationId, CancellationToken ct = default)
        => await _db.Set<PlanQuota>()
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.OrganizationId == organizationId, ct);

    public async Task UpsertAsync(PlanQuota quota, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(quota);

        var existing = await _db.Set<PlanQuota>()
            .FirstOrDefaultAsync(q => q.OrganizationId == quota.OrganizationId, ct);

        if (existing is null)
        {
            _db.Set<PlanQuota>().Add(quota);
        }
        else
        {
            existing.MaxDesigns = quota.MaxDesigns;
            existing.MaxCollaboratorsPerDesign = quota.MaxCollaboratorsPerDesign;
            existing.MaxPlugins = quota.MaxPlugins;
            existing.MaxLibraryVersions = quota.MaxLibraryVersions;
            existing.MaxNodesPerDesign = quota.MaxNodesPerDesign;
            _db.Set<PlanQuota>().Update(existing);
        }

        await _db.SaveChangesAsync(ct);
        _logger.LogDebug("Upserted plan quota for organization {OrganizationId}", quota.OrganizationId);
    }

    public async Task<int> CountDesignsAsync(Guid organizationId, CancellationToken ct = default)
        => await _db.Set<InfraDesign>().CountAsync(d => d.OrganizationId == organizationId, ct);

    public async Task<int> CountCollaboratorsAsync(Guid designId, CancellationToken ct = default)
        => await _db.Set<DesignCollaborator>().CountAsync(c => c.DesignId == designId, ct);

    public async Task<int> CountPluginsAsync(Guid organizationId, CancellationToken ct = default)
        => await _db.Set<PluginInstallation>().CountAsync(p => p.OrganizationId == organizationId, ct);

    public async Task<int> CountLibraryVersionsAsync(Guid organizationId, CancellationToken ct = default)
        => await _db.Set<LibraryVersion>().CountAsync(v => v.OrganizationId == organizationId, ct);

    public async Task<int> CountNodesAsync(Guid designId, CancellationToken ct = default)
        => await _db.Set<DesignNode>().CountAsync(n => n.DesignId == designId, ct);
}
