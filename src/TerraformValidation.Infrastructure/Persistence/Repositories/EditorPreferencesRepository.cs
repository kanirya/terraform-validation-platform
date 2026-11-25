using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

/// <summary>
/// EF Core repository over the <c>editor_preferences</c> table. Enforces the
/// one-row-per-user invariant by keying reads on <see cref="EditorPreferences.UserId"/>
/// and performing an upsert on write.
/// </summary>
public class EditorPreferencesRepository : IEditorPreferencesRepository
{
    private readonly PlatformDbContext _db;

    public EditorPreferencesRepository(PlatformDbContext db) => _db = db;

    public async Task<EditorPreferences?> GetByUserIdAsync(Guid userId, CancellationToken ct = default)
    {
        return await _db.EditorPreferences
            .FirstOrDefaultAsync(p => p.UserId == userId, ct);
    }

    public async Task<EditorPreferences> UpsertAsync(EditorPreferences preferences, CancellationToken ct = default)
    {
        var existing = await _db.EditorPreferences
            .FirstOrDefaultAsync(p => p.UserId == preferences.UserId, ct);

        if (existing is not null)
        {
            existing.Theme = preferences.Theme;
            existing.FontSize = preferences.FontSize;
            existing.TabSize = preferences.TabSize;
            existing.Keymap = preferences.Keymap;
            existing.LayoutJson = preferences.LayoutJson;
            existing.UpdatedUtc = DateTime.UtcNow;
            _db.EditorPreferences.Update(existing);
        }
        else
        {
            if (preferences.Id == Guid.Empty)
                preferences.Id = Guid.NewGuid();
            preferences.UpdatedUtc = DateTime.UtcNow;
            _db.EditorPreferences.Add(preferences);
            existing = preferences;
        }

        await _db.SaveChangesAsync(ct);
        return existing;
    }
}
