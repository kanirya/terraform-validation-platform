using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class PromotionRepository : IPromotionRepository
{
    private readonly PlatformDbContext _db;

    public PromotionRepository(PlatformDbContext db) => _db = db;

    public async Task<Promotion?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.Promotions.FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    public async Task<List<Promotion>> GetByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
    {
        return await _db.Promotions
            .Where(p => p.SourceWorkspaceId == workspaceId || p.TargetWorkspaceId == workspaceId)
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<List<Promotion>> GetPendingByReviewerAsync(Guid reviewerId, CancellationToken ct = default)
    {
        return await _db.Promotions
            .Where(p => p.Status == "pending")
            .ToListAsync(ct);
    }

    public async Task<Promotion> AddAsync(Promotion promotion, CancellationToken ct = default)
    {
        _db.Promotions.Add(promotion);
        await _db.SaveChangesAsync(ct);
        return promotion;
    }

    public async Task UpdateAsync(Promotion promotion, CancellationToken ct = default)
    {
        _db.Promotions.Update(promotion);
        await _db.SaveChangesAsync(ct);
    }
}
