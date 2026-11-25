using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class WorkspaceRepository : IWorkspaceRepository
{
    private readonly PlatformDbContext _db;

    public WorkspaceRepository(PlatformDbContext db) => _db = db;

    public async Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default)
    {
        _db.Workspaces.Add(workspace);
        await _db.SaveChangesAsync(ct);
        return workspace;
    }

    public async Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == id, ct);
    }

    public async Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default)
    {
        var query = _db.Workspaces.AsQueryable();

        if (!string.IsNullOrWhiteSpace(environmentFilter))
            query = query.Where(w => w.EnvironmentName == environmentFilter);

        return await query.OrderByDescending(w => w.CreatedAt).ToListAsync(ct);
    }

    public async Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default)
    {
        _db.Workspaces.Update(workspace);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var workspace = await _db.Workspaces.FirstOrDefaultAsync(w => w.Id == id, ct);
        if (workspace is not null)
        {
            _db.Workspaces.Remove(workspace);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default)
    {
        return await _db.Workspaces.AnyAsync(w => w.Name == name, ct);
    }
}
