using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class CostEstimateRepository : ICostEstimateRepository
{
    private readonly PlatformDbContext _db;

    public CostEstimateRepository(PlatformDbContext db) => _db = db;

    public async Task<CostEstimate?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
    {
        return await _db.CostEstimates
            .Include(c => c.Resources)
            .FirstOrDefaultAsync(c => c.RunId == runId, ct);
    }

    public async Task<List<CostEstimate>> GetByWorkspaceAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
    {
        var runIds = await _db.Runs
            .Where(r => r.WorkspaceId == workspaceId)
            .OrderByDescending(r => r.CreatedAt)
            .Take(recentRuns)
            .Select(r => r.Id)
            .ToListAsync(ct);

        return await _db.CostEstimates
            .Where(c => runIds.Contains(c.RunId))
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<CostEstimate> AddAsync(CostEstimate estimate, CancellationToken ct = default)
    {
        _db.CostEstimates.Add(estimate);
        await _db.SaveChangesAsync(ct);
        return estimate;
    }
}
