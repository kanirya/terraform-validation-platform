using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class GroupMappingRepository : IGroupMappingRepository
{
    private readonly PlatformDbContext _db;

    public GroupMappingRepository(PlatformDbContext db) => _db = db;

    public async Task<List<GroupMapping>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        return await _db.GroupMappings
            .Where(g => g.OrganizationId == orgId)
            .ToListAsync(ct);
    }

    public async Task<List<GroupMapping>> GetByGroupNameAsync(Guid orgId, string idpGroupName, CancellationToken ct = default)
    {
        return await _db.GroupMappings
            .Where(g => g.OrganizationId == orgId && g.IdpGroupName == idpGroupName)
            .ToListAsync(ct);
    }

    public async Task<GroupMapping> AddAsync(GroupMapping mapping, CancellationToken ct = default)
    {
        _db.GroupMappings.Add(mapping);
        await _db.SaveChangesAsync(ct);
        return mapping;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.GroupMappings.FirstOrDefaultAsync(g => g.Id == id, ct);
        if (entity is not null)
        {
            _db.GroupMappings.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }
}
