using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

/// <summary>
/// Repository over the <see cref="EditorPreferences"/> entity. There is at most one
/// row per user (<see cref="EditorPreferences.UserId"/> is unique), so reads are keyed
/// by user id and writes are upserts.
/// </summary>
public interface IEditorPreferencesRepository
{
    /// <summary>
    /// Returns the preferences row for <paramref name="userId"/>, or <c>null</c> when
    /// the user has never persisted any preferences.
    /// </summary>
    Task<EditorPreferences?> GetByUserIdAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Inserts or updates the single preferences row for the given user, setting
    /// <see cref="EditorPreferences.UpdatedUtc"/> to the current time. Returns the
    /// persisted entity.
    /// </summary>
    Task<EditorPreferences> UpsertAsync(EditorPreferences preferences, CancellationToken ct = default);
}
