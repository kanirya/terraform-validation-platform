using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence;

public class PolicyEvaluationRepository : IPolicyEvaluationRepository
{
    private readonly PlatformDbContext _db;

    public PolicyEvaluationRepository(PlatformDbContext db) => _db = db;

    public async Task SaveAsync(PolicyEvaluation evaluation, CancellationToken ct = default)
    {
        _db.PolicyEvaluations.Add(evaluation);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<PolicyEvaluation?> GetByRunIdAsync(Guid runId, CancellationToken ct = default)
    {
        return await _db.PolicyEvaluations
            .Include(e => e.RuleResults)
            .FirstOrDefaultAsync(e => e.RunId == runId, ct);
    }

    public async Task UpdateOverrideAsync(Guid runId, string overrideBy, CancellationToken ct = default)
    {
        var evaluation = await _db.PolicyEvaluations
            .FirstOrDefaultAsync(e => e.RunId == runId, ct);

        if (evaluation is not null)
        {
            evaluation.OverrideBy = overrideBy;
            evaluation.OverrideAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
    }
}
