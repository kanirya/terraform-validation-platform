using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IWorkspaceService
{
    Task<WorkspaceResponse> CreateAsync(CreateWorkspaceRequest request, CancellationToken ct = default, Guid? organizationId = null);
    Task<WorkspaceResponse?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<WorkspaceResponse>> ListAsync(string? environmentFilter = null, CancellationToken ct = default);
    Task<WorkspaceResponse> UpdateAsync(Guid id, UpdateWorkspaceRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<Guid> TriggerRunAsync(Guid workspaceId, CancellationToken ct = default, bool refreshFirst = false, string? initiatedBy = null);
    Task<List<Domain.Entities.Run>> ListRunsForWorkspaceAsync(Guid workspaceId, string terraformDirectoryPath, CancellationToken ct = default);
}
