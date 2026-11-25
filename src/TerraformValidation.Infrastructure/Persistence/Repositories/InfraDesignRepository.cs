using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public sealed class InfraDesignRepository : IInfraDesignRepository
{
    private readonly PlatformDbContext _db;
    private readonly ILogger<InfraDesignRepository> _logger;

    public InfraDesignRepository(PlatformDbContext db, ILogger<InfraDesignRepository> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<InfraDesign?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        _logger.LogDebug("Fetching infrastructure design {DesignId}", id);

        return await _db.Set<InfraDesign>()
            .FirstOrDefaultAsync(d => d.Id == id, ct);
    }

    public async Task<InfraDesign?> GetByIdWithGraphAsync(Guid id, CancellationToken ct = default)
    {
        _logger.LogDebug("Fetching infrastructure design {DesignId} with graph", id);

        return await _db.Set<InfraDesign>()
            .Include(d => d.Nodes)
            .Include(d => d.Edges)
            .FirstOrDefaultAsync(d => d.Id == id, ct);
    }

    public async Task<List<InfraDesign>> GetByOrganizationAsync(
        Guid orgId,
        int offset = 0,
        int limit = 50,
        CancellationToken ct = default)
    {
        _logger.LogDebug("Listing infrastructure designs for org {OrgId} (offset={Offset}, limit={Limit})",
            orgId, offset, limit);

        return await _db.Set<InfraDesign>()
            .Where(d => d.OrganizationId == orgId)
            .OrderByDescending(d => d.CreatedAt)
            .Skip(offset)
            .Take(limit)
            .AsNoTracking()
            .ToListAsync(ct);
    }

    public async Task<InfraDesign> AddAsync(InfraDesign design, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(design, nameof(design));

        _logger.LogDebug("Adding infrastructure design {DesignId} ({Name})", design.Id, design.Name);

        _db.Set<InfraDesign>().Add(design);
        await _db.SaveChangesAsync(ct);

        _logger.LogDebug("Infrastructure design {DesignId} saved successfully", design.Id);

        return design;
    }

    public async Task UpdateAsync(InfraDesign design, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(design, nameof(design));

        _logger.LogDebug("Updating infrastructure design {DesignId}", design.Id);

        _db.Set<InfraDesign>().Update(design);
        await _db.SaveChangesAsync(ct);

        _logger.LogDebug("Infrastructure design {DesignId} updated successfully", design.Id);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        _logger.LogDebug("Deleting infrastructure design {DesignId}", id);

        var design = await _db.Set<InfraDesign>()
            .FirstOrDefaultAsync(d => d.Id == id, ct);

        if (design is null)
        {
            _logger.LogWarning("Infrastructure design {DesignId} not found for deletion", id);
            throw new InvalidOperationException($"Infrastructure design '{id}' not found.");
        }

        _db.Set<InfraDesign>().Remove(design);
        await _db.SaveChangesAsync(ct);

        _logger.LogDebug("Infrastructure design {DesignId} deleted successfully (cascade removes nodes/edges)", id);
    }

    public async Task SaveGraphAsync(
        Guid designId,
        List<DesignNode> nodes,
        List<DesignEdge> edges,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(nodes, nameof(nodes));
        ArgumentNullException.ThrowIfNull(edges, nameof(edges));

        _logger.LogDebug("Saving graph for design {DesignId} ({NodeCount} nodes, {EdgeCount} edges)",
            designId, nodes.Count, edges.Count);

        // Remove existing nodes and edges for this design efficiently
        await _db.Set<DesignEdge>()
            .Where(e => e.DesignId == designId)
            .ExecuteDeleteAsync(ct);

        await _db.Set<DesignNode>()
            .Where(n => n.DesignId == designId)
            .ExecuteDeleteAsync(ct);

        // Assign design ID to all new nodes and edges
        foreach (var node in nodes)
        {
            node.DesignId = designId;
            if (node.Id == Guid.Empty)
            {
                node.Id = Guid.NewGuid();
            }
        }

        foreach (var edge in edges)
        {
            edge.DesignId = designId;
            if (edge.Id == Guid.Empty)
            {
                edge.Id = Guid.NewGuid();
            }
        }

        // Add new graph data
        _db.Set<DesignNode>().AddRange(nodes);
        _db.Set<DesignEdge>().AddRange(edges);

        await _db.SaveChangesAsync(ct);

        _logger.LogDebug("Graph saved for design {DesignId} successfully", designId);
    }
}
