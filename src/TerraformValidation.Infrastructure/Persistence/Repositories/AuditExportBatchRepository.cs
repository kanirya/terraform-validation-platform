using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class AuditExportBatchRepository : IAuditExportBatchRepository
{
    private readonly PlatformDbContext _db;

    public AuditExportBatchRepository(PlatformDbContext db) => _db = db;

    public async Task<List<AuditExportBatch>> GetPendingAsync(CancellationToken ct = default)
    {
        return await _db.AuditExportBatches
            .Where(b => b.Status == "pending")
            .OrderBy(b => b.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<List<AuditExportBatch>> GetFailedAsync(CancellationToken ct = default)
    {
        return await _db.AuditExportBatches
            .Where(b => b.Status == "failed")
            .OrderBy(b => b.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<AuditExportBatch?> GetOpenBatchAsync(Guid destinationId, int maxSize, CancellationToken ct = default)
    {
        return await _db.AuditExportBatches
            .Where(b => b.DestinationId == destinationId && b.Status == "pending" && b.EventCount < maxSize)
            .OrderBy(b => b.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<AuditExportBatch> AddAsync(AuditExportBatch batch, CancellationToken ct = default)
    {
        _db.AuditExportBatches.Add(batch);
        await _db.SaveChangesAsync(ct);
        return batch;
    }

    public async Task UpdateAsync(AuditExportBatch batch, CancellationToken ct = default)
    {
        _db.AuditExportBatches.Update(batch);
        await _db.SaveChangesAsync(ct);
    }
}
