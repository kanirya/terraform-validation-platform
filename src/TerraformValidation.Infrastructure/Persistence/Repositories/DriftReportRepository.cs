using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class DriftReportRepository : IDriftReportRepository
{
    private readonly PlatformDbContext _db;

    public DriftReportRepository(PlatformDbContext db) => _db = db;

    public async Task<DriftReport> AddAsync(DriftReport report, CancellationToken ct = default)
    {
        _db.DriftReports.Add(report);
        await _db.SaveChangesAsync(ct);
        return report;
    }

    public async Task<DriftReport?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.DriftReports.FirstOrDefaultAsync(r => r.Id == id, ct);
    }

    public async Task<List<DriftReport>> ListByEnvironmentAsync(EnvironmentName env, CancellationToken ct = default)
    {
        // Legacy method — DriftReport no longer has Environment field.
        // Return all reports ordered by DetectedAt descending.
        return await _db.DriftReports
            .OrderByDescending(r => r.DetectedAt)
            .ToListAsync(ct);
    }
}
