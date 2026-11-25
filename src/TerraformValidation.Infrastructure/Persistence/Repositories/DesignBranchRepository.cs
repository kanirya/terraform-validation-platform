using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public sealed class DesignBranchRepository : IDesignBranchRepository
{
    private readonly PlatformDbContext _db;
    private readonly ILogger<DesignBranchRepository> _logger;

    public DesignBranchRepository(PlatformDbContext db, ILogger<DesignBranchRepository> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DesignBranch> AddAsync(DesignBranch branch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(branch, nameof(branch));

        _logger.LogDebug("Creating design branch {BranchId} ('{Name}') for design {DesignId}",
            branch.Id, branch.Name, branch.DesignId);

        _db.Set<DesignBranch>().Add(branch);
        await _db.SaveChangesAsync(ct);

        return branch;
    }

    public async Task<DesignBranch?> GetByIdAsync(Guid branchId, CancellationToken ct = default)
    {
        return await _db.Set<DesignBranch>()
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == branchId, ct);
    }

    public async Task<List<DesignBranch>> GetByDesignAsync(Guid designId, CancellationToken ct = default)
    {
        return await _db.Set<DesignBranch>()
            .AsNoTracking()
            .Where(b => b.DesignId == designId)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task UpdateAsync(DesignBranch branch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(branch, nameof(branch));

        _logger.LogDebug("Updating design branch {BranchId} (head version {HeadVersionId})",
            branch.Id, branch.HeadVersionId);

        _db.Set<DesignBranch>().Update(branch);
        await _db.SaveChangesAsync(ct);
    }
}
