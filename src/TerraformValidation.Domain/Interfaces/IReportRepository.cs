using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface IReportRepository
{
    Task<Report> AddAsync(Report report, CancellationToken ct = default);
    Task<Report?> GetByRunIdAsync(Guid runId, CancellationToken ct = default);
}
