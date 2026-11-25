using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 17: Settings and Layout Round-Trip Persistence
///
/// For any Editor_Settings and layout size map persisted for a user, reading the persisted
/// preferences back yields an equivalent settings and layout payload; and where no
/// preferences have been persisted, reading yields the documented default settings and the
/// default (empty) layout.
///
/// Component under test: EditorSettingsService.SaveSettingsAsync / GetSettingsAsync over an
/// in-memory IEditorPreferencesRepository (one row per user, upsert semantics).
///
/// Validates: Requirements 9.3, 9.4, 11.3, 11.4
/// </summary>
public class SettingsLayoutRoundTripPropertyTests
{
    // ---- Generators ----

    // Non-null theme/keymap strings; free-form to exercise the pass-through columns.
    private static Gen<string> NonNullStringGen() =>
        ArbMap.Default.GeneratorFor<string>().Where(s => s is not null);

    // Finite doubles including fractional values. System.Text.Json round-trips any finite
    // double exactly (shortest round-trippable representation), so no precision constraint is
    // needed; only NaN/Infinity are excluded because they are not valid JSON numbers.
    private static Gen<double> FiniteDoubleGen() =>
        Gen.Choose(-1_000_000, 1_000_000).SelectMany(whole =>
            Gen.Choose(0, 999).Select(frac => whole + frac / 1000.0));

    // Panel names drawn from a realistic set so multi-entry maps are common and dedupe cleanly.
    private static Gen<string> PanelKeyGen() =>
        Gen.Elements("sidebar", "panel", "terminal", "problems", "explorer", "editor", "aux", "bottom");

    // Layout maps of size 0..6 — includes the empty map and multi-entry maps with fractional
    // values. Last-write-wins on duplicate keys mirrors Dictionary construction semantics.
    private static Gen<Dictionary<string, double>> LayoutGen() =>
        Gen.Choose(0, 6).SelectMany(count =>
            Gen.ListOf(
                PanelKeyGen().SelectMany(k => FiniteDoubleGen().Select(v => (Key: k, Value: v))),
                count)
            .Select(pairs =>
            {
                var map = new Dictionary<string, double>();
                foreach (var (key, value) in pairs)
                    map[key] = value;
                return map;
            }));

    private static Gen<EditorSettingsDto> SettingsGen() =>
        NonNullStringGen().SelectMany(theme =>
        Gen.Choose(1, 72).SelectMany(fontSize =>
        Gen.Choose(1, 16).SelectMany(tabSize =>
        NonNullStringGen().SelectMany(keymap =>
        LayoutGen().Select(layout =>
            new EditorSettingsDto(theme, fontSize, tabSize, keymap, layout))))));

    private static bool LayoutsEqual(Dictionary<string, double> a, Dictionary<string, double> b)
    {
        if (a.Count != b.Count)
            return false;
        foreach (var kvp in a)
        {
            if (!b.TryGetValue(kvp.Key, out var other) || other != kvp.Value)
                return false;
        }
        return true;
    }

    private static bool SettingsEqual(EditorSettingsDto expected, EditorSettingsDto actual) =>
        expected.Theme == actual.Theme
        && expected.FontSize == actual.FontSize
        && expected.TabSize == actual.TabSize
        && expected.Keymap == actual.Keymap
        && LayoutsEqual(expected.Layout, actual.Layout);

    // ---- Properties ----

    [Property(MaxTest = 200)]
    public Property SaveThenGet_RoundTripsSettingsAndLayout()
    {
        return Prop.ForAll(Arb.From(SettingsGen()), input =>
        {
            var service = new EditorSettingsService(new InMemoryEditorPreferencesRepository());
            var userId = Guid.NewGuid();

            var saved = service.SaveSettingsAsync(userId, input).GetAwaiter().GetResult();
            var loaded = service.GetSettingsAsync(userId).GetAwaiter().GetResult();

            // The save result and a subsequent independent read are both equivalent to the input.
            return SettingsEqual(input, saved) && SettingsEqual(input, loaded);
        });
    }

    [Fact]
    public async Task GetSettings_ReturnsDocumentedDefaults_ForFreshUserWithNothingPersisted()
    {
        var service = new EditorSettingsService(new InMemoryEditorPreferencesRepository());

        var settings = await service.GetSettingsAsync(Guid.NewGuid());

        Assert.Equal("terraform-dark", settings.Theme);
        Assert.Equal(14, settings.FontSize);
        Assert.Equal(2, settings.TabSize);
        Assert.Equal("default", settings.Keymap);
        Assert.Empty(settings.Layout);
    }

    // ---- In-memory repository fake (one row per user, upsert semantics) ----

    private sealed class InMemoryEditorPreferencesRepository : IEditorPreferencesRepository
    {
        private readonly Dictionary<Guid, EditorPreferences> _rows = new();

        public Task<EditorPreferences?> GetByUserIdAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult(_rows.TryGetValue(userId, out var row) ? row : null);

        public Task<EditorPreferences> UpsertAsync(EditorPreferences preferences, CancellationToken ct = default)
        {
            if (_rows.TryGetValue(preferences.UserId, out var existing))
            {
                existing.Theme = preferences.Theme;
                existing.FontSize = preferences.FontSize;
                existing.TabSize = preferences.TabSize;
                existing.Keymap = preferences.Keymap;
                existing.LayoutJson = preferences.LayoutJson;
                existing.UpdatedUtc = DateTime.UtcNow;
                return Task.FromResult(existing);
            }

            if (preferences.Id == Guid.Empty)
                preferences.Id = Guid.NewGuid();
            preferences.UpdatedUtc = DateTime.UtcNow;
            _rows[preferences.UserId] = preferences;
            return Task.FromResult(preferences);
        }
    }
}
