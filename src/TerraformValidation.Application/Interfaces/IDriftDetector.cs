using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

public interface IDriftDetector
{
    Task<DriftReport> DetectDriftAsync(EnvironmentName environment, CancellationToken ct = default);
    Task<DriftSchedule?> GetScheduleAsync(Guid workspaceId, CancellationToken ct = default);
    Task<DriftSchedule> UpdateScheduleAsync(Guid workspaceId, bool enabled, int intervalHours, CancellationToken ct = default);
    Task<DriftReport> TriggerCheckAsync(Guid workspaceId, CancellationToken ct = default);
    Task<List<DriftReport>> GetReportsAsync(Guid workspaceId, int page = 1, int pageSize = 10, CancellationToken ct = default);
    Task ExecuteScheduledChecksAsync(CancellationToken ct = default);
}
