using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class ArtifactRepository : IArtifactRepository
{
    private readonly PlatformDbContext _db;

    public ArtifactRepository(PlatformDbContext db) => _db = db;

    public async Task<PlanArtifact> AddAsync(PlanArtifact artifact, CancellationToken ct = default)
    {
        _db.PlanArtifacts.Add(artifact);
        await _db.SaveChangesAsync(ct);
        return artifact;
    }

    public async Task<PlanArtifact?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
    {
        return await _db.PlanArtifacts.FirstOrDefaultAsync(a => a.RunId == runId, ct);
    }

    public async Task DeleteByRunIdAsync(Guid runId, CancellationToken ct = default)
    {
        var artifact = await _db.PlanArtifacts.FirstOrDefaultAsync(a => a.RunId == runId, ct);
        if (artifact is not null)
        {
            _db.PlanArtifacts.Remove(artifact);
            await _db.SaveChangesAsync(ct);
        }
    }
}
