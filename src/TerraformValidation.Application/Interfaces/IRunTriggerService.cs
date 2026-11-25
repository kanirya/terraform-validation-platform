using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface IRunTriggerService
{
    Task<RunTrigger> CreateAsync(Guid sourceWorkspaceId, Guid destinationWorkspaceId, Guid orgId, string createdBy, CancellationToken ct = default);
    Task DeleteAsync(Guid triggerId, CancellationToken ct = default);
    Task<List<RunTrigger>> GetByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default);
    Task<List<TriggerExecution>> GetExecutionsAsync(Guid triggerId, int page = 1, int pageSize = 10, CancellationToken ct = default);
    Task ExecuteTriggersForRunAsync(Guid sourceWorkspaceId, Guid sourceRunId, CancellationToken ct = default);
}
