using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Interfaces;

public interface IDriftReportRepository
{
    Task<DriftReport> AddAsync(DriftReport report, CancellationToken ct = default);
    Task<DriftReport?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<DriftReport>> ListByEnvironmentAsync(EnvironmentName env, CancellationToken ct = default);
}
