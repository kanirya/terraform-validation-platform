using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class EnvironmentConfigRepository : IEnvironmentConfigRepository
{
    private readonly PlatformDbContext _db;

    public EnvironmentConfigRepository(PlatformDbContext db) => _db = db;

    public async Task<EnvironmentConfig?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        return await _db.EnvironmentConfigs.FirstOrDefaultAsync(e => e.OrganizationId == orgId, ct);
    }

    public async Task<EnvironmentConfig> UpsertAsync(EnvironmentConfig config, CancellationToken ct = default)
    {
        var existing = await _db.EnvironmentConfigs
            .FirstOrDefaultAsync(e => e.OrganizationId == config.OrganizationId, ct);

        if (existing is not null)
        {
            existing.DevAutoCleanupDays = config.DevAutoCleanupDays;
            existing.StagingRequiredApprovers = config.StagingRequiredApprovers;
            existing.ProductionRequiredApprovers = config.ProductionRequiredApprovers;
            existing.UpdatedAt = DateTime.UtcNow;
            _db.EnvironmentConfigs.Update(existing);
        }
        else
        {
            config.UpdatedAt = DateTime.UtcNow;
            _db.EnvironmentConfigs.Add(config);
            existing = config;
        }

        await _db.SaveChangesAsync(ct);
        return existing;
    }
}
