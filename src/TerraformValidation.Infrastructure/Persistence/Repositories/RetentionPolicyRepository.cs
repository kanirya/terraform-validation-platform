using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class RetentionPolicyRepository : IRetentionPolicyRepository
{
    private readonly PlatformDbContext _db;

    public RetentionPolicyRepository(PlatformDbContext db) => _db = db;

    public async Task<RetentionPolicy?> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        return await _db.RetentionPolicies.FirstOrDefaultAsync(r => r.OrganizationId == orgId, ct);
    }

    public async Task<RetentionPolicy> UpsertAsync(RetentionPolicy policy, CancellationToken ct = default)
    {
        var existing = await _db.RetentionPolicies
            .FirstOrDefaultAsync(r => r.OrganizationId == policy.OrganizationId, ct);

        if (existing is not null)
        {
            existing.RetentionDays = policy.RetentionDays;
            existing.UpdatedAt = DateTime.UtcNow;
            _db.RetentionPolicies.Update(existing);
        }
        else
        {
            policy.UpdatedAt = DateTime.UtcNow;
            _db.RetentionPolicies.Add(policy);
            existing = policy;
        }

        await _db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task<List<RetentionPolicy>> GetAllAsync(CancellationToken ct = default)
    {
        return await _db.RetentionPolicies.ToListAsync(ct);
    }
}
