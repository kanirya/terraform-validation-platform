using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Persistence;

public class PolicySetRepository : IPolicySetRepository
{
    private readonly PlatformDbContext _db;

    public PolicySetRepository(PlatformDbContext db) => _db = db;

    public async Task<List<PolicySet>> GetByOrgAsync(Guid organizationId, CancellationToken ct = default)
    {
        return await _db.PolicySets
            .Include(p => p.Rules.OrderBy(r => r.SortOrder))
            .Include(p => p.WorkspaceAssignments)
            .Where(p => p.OrganizationId == organizationId)
            .OrderBy(p => p.Name)
            .ToListAsync(ct);
    }

    public async Task<PolicySet?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.PolicySets
            .Include(p => p.Rules.OrderBy(r => r.SortOrder))
            .Include(p => p.WorkspaceAssignments)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    public async Task<List<PolicySet>> GetApplicableForRunAsync(Guid organizationId, Guid? workspaceId, CancellationToken ct = default)
    {
        return await _db.PolicySets
            .Include(p => p.Rules.OrderBy(r => r.SortOrder))
            .Include(p => p.WorkspaceAssignments)
            .Where(p => p.OrganizationId == organizationId && p.IsEnabled)
            .Where(p => p.ScopeType == PolicyScopeType.Organization
                || (p.ScopeType == PolicyScopeType.Workspace
                    && workspaceId != null
                    && p.WorkspaceAssignments.Any(wa => wa.WorkspaceId == workspaceId)))
            .ToListAsync(ct);
    }

    public async Task<PolicySet> CreateAsync(PolicySet policySet, CancellationToken ct = default)
    {
        _db.PolicySets.Add(policySet);
        await _db.SaveChangesAsync(ct);
        return policySet;
    }

    public async Task UpdateAsync(PolicySet policySet, CancellationToken ct = default)
    {
        // Detach all tracked entities to avoid conflicts
        var trackedEntries = _db.ChangeTracker.Entries().ToList();
        foreach (var entry in trackedEntries)
            entry.State = EntityState.Detached;

        // Delete old rules and workspace assignments directly via SQL
        await _db.Database.ExecuteSqlRawAsync(
            "DELETE FROM policy_rules WHERE policy_set_id = {0}", policySet.Id);
        await _db.Database.ExecuteSqlRawAsync(
            "DELETE FROM policy_set_workspaces WHERE policy_set_id = {0}", policySet.Id);

        // Attach and update the policy set
        _db.PolicySets.Update(policySet);

        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var policySet = await _db.PolicySets.FindAsync(new object[] { id }, ct);
        if (policySet is not null)
        {
            _db.PolicySets.Remove(policySet);
            await _db.SaveChangesAsync(ct);
        }
    }
}
