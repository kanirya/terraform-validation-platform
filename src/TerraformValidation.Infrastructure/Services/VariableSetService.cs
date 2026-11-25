using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class VariableSetService : IVariableSetService
{
    private readonly PlatformDbContext _db;

    public VariableSetService(PlatformDbContext db)
    {
        _db = db;
    }

    public async Task<VariableSet> CreateAsync(Guid orgId, string name, string? description, string scope, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainValidationException("Name is required");

        var duplicate = await _db.VariableSets
            .AnyAsync(vs => vs.OrganizationId == orgId && vs.Name == name, ct);

        if (duplicate)
            throw new ConflictException("A variable set with this name already exists");

        var variableSet = new VariableSet
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Name = name,
            Description = description,
            Scope = scope,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _db.VariableSets.Add(variableSet);
        await _db.SaveChangesAsync(ct);

        return variableSet;
    }

    public async Task<VariableSet?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.VariableSets
            .Include(vs => vs.Variables)
            .Include(vs => vs.WorkspaceAssignments)
            .FirstOrDefaultAsync(vs => vs.Id == id, ct);
    }

    public async Task<List<VariableSet>> ListByOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        return await _db.VariableSets
            .Include(vs => vs.Variables)
            .Include(vs => vs.WorkspaceAssignments)
            .Where(vs => vs.OrganizationId == orgId)
            .OrderBy(vs => vs.Name)
            .ToListAsync(ct);
    }

    public async Task<VariableSet> UpdateAsync(Guid id, string name, string? description, string scope, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainValidationException("Name is required");

        var variableSet = await _db.VariableSets.FindAsync(new object[] { id }, ct)
            ?? throw new NotFoundException("VariableSet", id);

        // Check for duplicate name in the same org (excluding current)
        var duplicate = await _db.VariableSets
            .AnyAsync(vs => vs.OrganizationId == variableSet.OrganizationId && vs.Name == name && vs.Id != id, ct);

        if (duplicate)
            throw new ConflictException("A variable set with this name already exists");

        variableSet.Name = name;
        variableSet.Description = description;
        variableSet.Scope = scope;
        variableSet.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return variableSet;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var variableSet = await _db.VariableSets.FindAsync(new object[] { id }, ct)
            ?? throw new NotFoundException("VariableSet", id);

        _db.VariableSets.Remove(variableSet);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<VariableSetVariable> AddVariableAsync(Guid setId, string key, string value, string? description, string category, bool sensitive, CancellationToken ct = default)
    {
        var variableSet = await _db.VariableSets.FindAsync(new object[] { setId }, ct)
            ?? throw new NotFoundException("VariableSet", setId);

        var duplicate = await _db.VariableSetVariables
            .AnyAsync(v => v.VariableSetId == setId && v.Key == key, ct);

        if (duplicate)
            throw new ConflictException("A variable with this key already exists in the set");

        var variable = new VariableSetVariable
        {
            Id = Guid.NewGuid(),
            VariableSetId = setId,
            Key = key,
            Value = value,
            Description = description,
            Category = category,
            Sensitive = sensitive,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _db.VariableSetVariables.Add(variable);
        await _db.SaveChangesAsync(ct);

        return variable;
    }

    public async Task<VariableSetVariable> UpdateVariableAsync(Guid setId, Guid varId, string? value, string? description, bool? sensitive, CancellationToken ct = default)
    {
        var variable = await _db.VariableSetVariables
            .FirstOrDefaultAsync(v => v.VariableSetId == setId && v.Id == varId, ct)
            ?? throw new NotFoundException("VariableSetVariable", varId);

        if (value is not null)
            variable.Value = value;
        if (description is not null)
            variable.Description = description;
        if (sensitive.HasValue)
            variable.Sensitive = sensitive.Value;

        variable.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        return variable;
    }

    public async Task RemoveVariableAsync(Guid setId, Guid varId, CancellationToken ct = default)
    {
        var variable = await _db.VariableSetVariables
            .FirstOrDefaultAsync(v => v.VariableSetId == setId && v.Id == varId, ct)
            ?? throw new NotFoundException("VariableSetVariable", varId);

        _db.VariableSetVariables.Remove(variable);
        await _db.SaveChangesAsync(ct);
    }

    public async Task AssignWorkspaceAsync(Guid setId, Guid workspaceId, CancellationToken ct = default)
    {
        var variableSet = await _db.VariableSets.FindAsync(new object[] { setId }, ct)
            ?? throw new NotFoundException("VariableSet", setId);

        var existing = await _db.VariableSetWorkspaces
            .AnyAsync(vsw => vsw.VariableSetId == setId && vsw.WorkspaceId == workspaceId, ct);

        if (existing)
            return; // Already assigned, idempotent

        var assignment = new VariableSetWorkspace
        {
            VariableSetId = setId,
            WorkspaceId = workspaceId
        };

        _db.VariableSetWorkspaces.Add(assignment);
        await _db.SaveChangesAsync(ct);
    }

    public async Task UnassignWorkspaceAsync(Guid setId, Guid workspaceId, CancellationToken ct = default)
    {
        var assignment = await _db.VariableSetWorkspaces
            .FirstOrDefaultAsync(vsw => vsw.VariableSetId == setId && vsw.WorkspaceId == workspaceId, ct);

        if (assignment is null)
            return; // Already unassigned, idempotent

        _db.VariableSetWorkspaces.Remove(assignment);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<VariableSet>> GetApplicableForWorkspaceAsync(Guid workspaceId, Guid orgId, CancellationToken ct = default)
    {
        // Global sets for the org (apply to all workspaces without explicit assignment)
        var globalSets = await _db.VariableSets
            .Include(vs => vs.Variables)
            .Include(vs => vs.WorkspaceAssignments)
            .Where(vs => vs.OrganizationId == orgId && vs.Scope == "global")
            .ToListAsync(ct);

        // Workspace-specific sets explicitly assigned to this workspace
        var assignedSets = await _db.VariableSets
            .Include(vs => vs.Variables)
            .Include(vs => vs.WorkspaceAssignments)
            .Where(vs => vs.OrganizationId == orgId
                && vs.Scope == "workspace-specific"
                && vs.WorkspaceAssignments.Any(a => a.WorkspaceId == workspaceId))
            .ToListAsync(ct);

        // Combine: global sets + assigned workspace-specific sets
        var result = globalSets.Concat(assignedSets).OrderBy(vs => vs.Name).ToList();
        return result;
    }
}
