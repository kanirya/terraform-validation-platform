using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Application.Interfaces;

public interface IPipelineOrchestrator
{
    Task<Guid> StartRunAsync(RunRequest request, CancellationToken ct = default);
    Task<Run> GetRunAsync(Guid runId, CancellationToken ct = default);
    Task<List<Run>> ListRunsAsync(RunFilters filters, CancellationToken ct = default);
    Task CancelRunAsync(Guid runId, CancellationToken ct = default);
    Task ExecutePipelineAsync(Guid runId, CancellationToken ct = default, Guid? workspaceId = null);
}
