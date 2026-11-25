using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class AuditRepository : IAuditRepository
{
    private readonly PlatformDbContext _db;

    public AuditRepository(PlatformDbContext db) => _db = db;

    public async Task AddAsync(AuditEntry entry, CancellationToken ct = default)
    {
        _db.AuditEntries.Add(entry);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default)
    {
        var query = _db.AuditEntries.AsQueryable();

        if (filters.UserId is not null)
            query = query.Where(e => e.UserId == filters.UserId);

        if (filters.Operation is not null)
            query = query.Where(e => e.Operation == filters.Operation);

        if (filters.DateRange is not null)
        {
            query = query.Where(e => e.Timestamp >= filters.DateRange.From
                                  && e.Timestamp <= filters.DateRange.To);
        }

        return await query.OrderByDescending(e => e.Timestamp).ToListAsync(ct);
    }

    public async Task<List<AuditEntry>> GetRecentAsync(int count, CancellationToken ct = default)
    {
        return await _db.AuditEntries
            .OrderByDescending(e => e.Timestamp)
            .Take(count)
            .ToListAsync(ct);
    }

    public async Task<AuditEntry?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.AuditEntries.FirstOrDefaultAsync(e => e.Id == id, ct);
    }

    public async Task<int> DeleteOlderThanAsync(DateTime cutoff, CancellationToken ct = default)
    {
        return await _db.AuditEntries
            .Where(e => e.Timestamp < cutoff)
            .ExecuteDeleteAsync(ct);
    }

    public async Task<List<Guid?>> GetDistinctOrganizationIdsAsync(CancellationToken ct = default)
    {
        return await _db.AuditEntries
            .Select(e => e.OrganizationId)
            .Distinct()
            .ToListAsync(ct);
    }

    public async Task<int> DeleteOlderThanForOrgAsync(Guid? organizationId, DateTime cutoff, CancellationToken ct = default)
    {
        var query = _db.AuditEntries.Where(e => e.Timestamp < cutoff);

        query = organizationId is { } orgId
            ? query.Where(e => e.OrganizationId == orgId)
            : query.Where(e => e.OrganizationId == null);

        return await query.ExecuteDeleteAsync(ct);
    }
}
