using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class RunRepository : IRunRepository
{
    private readonly PlatformDbContext _db;

    public RunRepository(PlatformDbContext db) => _db = db;

    public async Task<Run> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.Runs.FirstOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new NotFoundException(nameof(Run), id);
    }

    public async Task<Run?> FindByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.Runs.FirstOrDefaultAsync(r => r.Id == id, ct);
    }

    public async Task<List<Run>> ListAsync(RunFilters filters, CancellationToken ct = default)
    {
        var query = _db.Runs.AsQueryable();

        if (filters.Environment is not null)
            query = query.Where(r => r.Environment == filters.Environment);

        if (filters.Status is not null)
            query = query.Where(r => r.Status == filters.Status);

        if (filters.InitiatedBy is not null)
            query = query.Where(r => r.InitiatedBy == filters.InitiatedBy);

        if (filters.DateRange is not null)
        {
            query = query.Where(r => r.CreatedAt >= filters.DateRange.From
                                  && r.CreatedAt <= filters.DateRange.To);
        }

        return await query.OrderByDescending(r => r.CreatedAt).ToListAsync(ct);
    }

    public async Task<List<Run>> ListAsync(RunFilters filters, IReadOnlyCollection<Guid>? workspaceIds, CancellationToken ct = default)
    {
        var query = _db.Runs.AsNoTracking().AsQueryable();
        if (workspaceIds is not null)
        {
            var ids = workspaceIds.ToList();
            query = query.Where(r => r.WorkspaceId != null && ids.Contains(r.WorkspaceId.Value));
        }
        if (filters.Environment is not null)
            query = query.Where(r => r.Environment == filters.Environment);
        if (filters.Status is not null)
            query = query.Where(r => r.Status == filters.Status);
        if (filters.InitiatedBy is not null)
            query = query.Where(r => r.InitiatedBy == filters.InitiatedBy);
        if (filters.DateRange is not null)
            query = query.Where(r => r.CreatedAt >= filters.DateRange.From && r.CreatedAt <= filters.DateRange.To);
        return await query.OrderByDescending(r => r.CreatedAt).ToListAsync(ct);
    }

    public async Task<Run?> GetLatestByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
    {
        return await _db.Runs
            .Where(r => r.WorkspaceId == workspaceId)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<Run> AddAsync(Run run, CancellationToken ct = default)
    {
        _db.Runs.Add(run);
        await _db.SaveChangesAsync(ct);
        return run;
    }

    public async Task UpdateAsync(Run run, CancellationToken ct = default)
    {
        _db.Runs.Update(run);
        await _db.SaveChangesAsync(ct);
    }
}
