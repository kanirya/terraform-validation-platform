using System.Text.Json;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Application service over <see cref="IEditorPreferencesRepository"/> that maps between
/// the persisted <see cref="EditorPreferences"/> entity (which stores layout as a JSON
/// string in <c>LayoutJson</c>) and the <see cref="EditorSettingsDto"/> exchanged with the
/// frontend (which carries layout as a <see cref="Dictionary{TKey, TValue}"/>). Returns the
/// documented defaults when a user has no persisted row.
/// </summary>
public class EditorSettingsService : IEditorSettingsService
{
    private readonly IEditorPreferencesRepository _repository;

    public EditorSettingsService(IEditorPreferencesRepository repository) => _repository = repository;

    public async Task<EditorSettingsDto> GetSettingsAsync(Guid userId, CancellationToken ct = default)
    {
        var prefs = await _repository.GetByUserIdAsync(userId, ct);
        return prefs is null ? EditorSettingsDefaults.Create() : ToDto(prefs);
    }

    public async Task<EditorSettingsDto> SaveSettingsAsync(Guid userId, EditorSettingsDto settings, CancellationToken ct = default)
    {
        var entity = new EditorPreferences
        {
            UserId = userId,
            Theme = settings.Theme,
            FontSize = settings.FontSize,
            TabSize = settings.TabSize,
            Keymap = settings.Keymap,
            LayoutJson = SerializeLayout(settings.Layout),
        };

        var saved = await _repository.UpsertAsync(entity, ct);
        return ToDto(saved);
    }

    private static EditorSettingsDto ToDto(EditorPreferences prefs) =>
        new(prefs.Theme, prefs.FontSize, prefs.TabSize, prefs.Keymap, DeserializeLayout(prefs.LayoutJson));

    /// <summary>
    /// Serializes the layout map to a JSON object string for the <c>layout_json</c> column.
    /// A null map is treated as empty (<c>{}</c>).
    /// </summary>
    public static string SerializeLayout(Dictionary<string, double>? layout) =>
        JsonSerializer.Serialize(layout ?? new Dictionary<string, double>());

    /// <summary>
    /// Deserializes the <c>layout_json</c> string back into a layout map, tolerating
    /// null, empty, or malformed JSON by returning an empty map.
    /// </summary>
    public static Dictionary<string, double> DeserializeLayout(string? layoutJson)
    {
        if (string.IsNullOrWhiteSpace(layoutJson))
            return new Dictionary<string, double>();

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, double>>(layoutJson)
                   ?? new Dictionary<string, double>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, double>();
        }
    }
}
