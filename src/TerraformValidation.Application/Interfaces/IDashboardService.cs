using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IDashboardService
{
    Task<DashboardResponse> GetDashboardAsync(Guid userId, Guid orgId, CancellationToken ct = default);
}
