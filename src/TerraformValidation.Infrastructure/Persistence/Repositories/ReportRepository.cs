using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class ReportRepository : IReportRepository
{
    private readonly PlatformDbContext _db;

    public ReportRepository(PlatformDbContext db) => _db = db;

    public async Task<Report> AddAsync(Report report, CancellationToken ct = default)
    {
        _db.Reports.Add(report);
        await _db.SaveChangesAsync(ct);
        return report;
    }

    public async Task<Report?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
    {
        return await _db.Reports.FirstOrDefaultAsync(r => r.RunId == runId, ct);
    }
}
