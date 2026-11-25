using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class ExportDestinationRepository : IExportDestinationRepository
{
    private readonly PlatformDbContext _db;

    public ExportDestinationRepository(PlatformDbContext db) => _db = db;

    public async Task<List<ExportDestination>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        return await _db.ExportDestinations
            .Where(e => e.OrganizationId == orgId)
            .ToListAsync(ct);
    }

    public async Task<ExportDestination?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.ExportDestinations.FirstOrDefaultAsync(e => e.Id == id, ct);
    }

    public async Task<ExportDestination> AddAsync(ExportDestination destination, CancellationToken ct = default)
    {
        _db.ExportDestinations.Add(destination);
        await _db.SaveChangesAsync(ct);
        return destination;
    }

    public async Task UpdateAsync(ExportDestination destination, CancellationToken ct = default)
    {
        _db.ExportDestinations.Update(destination);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.ExportDestinations.FirstOrDefaultAsync(e => e.Id == id, ct);
        if (entity is not null)
        {
            _db.ExportDestinations.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }
}
