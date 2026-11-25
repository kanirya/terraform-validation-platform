using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface IWorkspaceRepository
{
    Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default);
    Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default);
    Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default);
}
