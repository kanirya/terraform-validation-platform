using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class AiModelPreferenceRepository : IAiModelPreferenceRepository
{
    private readonly PlatformDbContext _db;

    public AiModelPreferenceRepository(PlatformDbContext db) => _db = db;

    public async Task<AiModelPreference?> GetAsync(Guid userId, Guid? workspaceId, CancellationToken ct = default)
    {
        return await _db.AiModelPreferences
            .FirstOrDefaultAsync(p => p.UserId == userId && p.WorkspaceId == workspaceId, ct);
    }

    public async Task<AiModelPreference> UpsertAsync(AiModelPreference preference, CancellationToken ct = default)
    {
        var existing = await _db.AiModelPreferences
            .FirstOrDefaultAsync(p => p.UserId == preference.UserId && p.WorkspaceId == preference.WorkspaceId, ct);

        if (existing is not null)
        {
            existing.ProviderId = preference.ProviderId;
            _db.AiModelPreferences.Update(existing);
        }
        else
        {
            _db.AiModelPreferences.Add(preference);
            existing = preference;
        }

        await _db.SaveChangesAsync(ct);
        return existing;
    }
}
