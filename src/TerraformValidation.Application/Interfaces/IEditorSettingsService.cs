using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Application service that exposes a user's editor settings + layout to the
/// <c>EditorSettingsController</c>. Reads return the persisted preferences or the
/// documented defaults when no row exists; writes upsert the single per-user row.
/// </summary>
public interface IEditorSettingsService
{
    /// <summary>
    /// Returns the settings + layout for <paramref name="userId"/>. When the user has
    /// no persisted preferences, the documented defaults (see <see cref="EditorSettingsDefaults"/>)
    /// are returned instead.
    /// </summary>
    Task<EditorSettingsDto> GetSettingsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Upserts the settings + layout for <paramref name="userId"/> (one row per user)
    /// and returns the persisted values.
    /// </summary>
    Task<EditorSettingsDto> SaveSettingsAsync(Guid userId, EditorSettingsDto settings, CancellationToken ct = default);
}

/// <summary>
/// The documented default editor settings applied when a user has no persisted
/// preferences row. These match the <c>EditorPreferences</c> entity defaults.
/// </summary>
public static class EditorSettingsDefaults
{
    public const string Theme = "terraform-dark";
    public const int FontSize = 14;
    public const int TabSize = 2;
    public const string Keymap = "default";

    /// <summary>Creates a fresh defaults DTO with an empty layout map.</summary>
    public static EditorSettingsDto Create() =>
        new(Theme, FontSize, TabSize, Keymap, new Dictionary<string, double>());
}
