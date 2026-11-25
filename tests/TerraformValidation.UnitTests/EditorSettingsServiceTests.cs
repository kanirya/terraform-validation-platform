using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

public class EditorSettingsServiceTests
{
    // ---- Default fallback (Requirements 9.5, 11.5) ----

    [Fact]
    public async Task GetSettings_ReturnsDocumentedDefaults_WhenNoRowExists()
    {
        var service = new EditorSettingsService(new FakeRepo());

        var settings = await service.GetSettingsAsync(Guid.NewGuid());

        Assert.Equal("terraform-dark", settings.Theme);
        Assert.Equal(14, settings.FontSize);
        Assert.Equal(2, settings.TabSize);
        Assert.Equal("default", settings.Keymap);
        Assert.Empty(settings.Layout);
    }

    [Fact]
    public async Task GetSettings_ReturnsPersistedValues_WhenRowExists()
    {
        var userId = Guid.NewGuid();
        var repo = new FakeRepo
        {
            Row = new EditorPreferences
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Theme = "light",
                FontSize = 18,
                TabSize = 4,
                Keymap = "vim",
                LayoutJson = "{\"sidebar\":260,\"panel\":200.5}",
            }
        };
        var service = new EditorSettingsService(repo);

        var settings = await service.GetSettingsAsync(userId);

        Assert.Equal("light", settings.Theme);
        Assert.Equal(18, settings.FontSize);
        Assert.Equal(4, settings.TabSize);
        Assert.Equal("vim", settings.Keymap);
        Assert.Equal(260d, settings.Layout["sidebar"]);
        Assert.Equal(200.5d, settings.Layout["panel"]);
    }

    // ---- Round-trip persistence (Requirements 9.3, 9.4, 11.3, 11.4) ----

    [Fact]
    public async Task SaveThenGet_RoundTripsSettingsAndLayout()
    {
        var userId = Guid.NewGuid();
        var repo = new FakeRepo();
        var service = new EditorSettingsService(repo);

        var input = new EditorSettingsDto(
            "terraform-dark", 16, 3, "emacs",
            new Dictionary<string, double> { ["sidebar"] = 300, ["panel"] = 120.25 });

        var saved = await service.SaveSettingsAsync(userId, input);
        var loaded = await service.GetSettingsAsync(userId);

        // Save returns the persisted values...
        Assert.Equal(input.Theme, saved.Theme);
        Assert.Equal(input.FontSize, saved.FontSize);
        Assert.Equal(input.TabSize, saved.TabSize);
        Assert.Equal(input.Keymap, saved.Keymap);
        Assert.Equal(input.Layout, saved.Layout);

        // ...and a subsequent read is equivalent.
        Assert.Equal(input.Theme, loaded.Theme);
        Assert.Equal(input.FontSize, loaded.FontSize);
        Assert.Equal(input.TabSize, loaded.TabSize);
        Assert.Equal(input.Keymap, loaded.Keymap);
        Assert.Equal(input.Layout, loaded.Layout);
    }

    [Fact]
    public async Task Save_UpsertsSingleRowPerUser()
    {
        var userId = Guid.NewGuid();
        var repo = new FakeRepo();
        var service = new EditorSettingsService(repo);

        await service.SaveSettingsAsync(userId,
            new EditorSettingsDto("a", 10, 2, "default", new Dictionary<string, double>()));
        await service.SaveSettingsAsync(userId,
            new EditorSettingsDto("b", 20, 4, "vim", new Dictionary<string, double> { ["sidebar"] = 100 }));

        Assert.Single(repo.Rows);
        var loaded = await service.GetSettingsAsync(userId);
        Assert.Equal("b", loaded.Theme);
        Assert.Equal(20, loaded.FontSize);
        Assert.Equal(100d, loaded.Layout["sidebar"]);
    }

    // ---- Layout (de)serialization edge cases ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{}")]
    [InlineData("not-json")]
    public void DeserializeLayout_ReturnsEmptyMap_ForNullEmptyOrMalformed(string? json)
    {
        var map = EditorSettingsService.DeserializeLayout(json);

        Assert.NotNull(map);
        Assert.Empty(map);
    }

    [Fact]
    public void SerializeThenDeserialize_PreservesLayoutMap()
    {
        var original = new Dictionary<string, double> { ["sidebar"] = 260, ["panel"] = 200.75, ["terminal"] = 0 };

        var roundTripped = EditorSettingsService.DeserializeLayout(
            EditorSettingsService.SerializeLayout(original));

        Assert.Equal(original, roundTripped);
    }

    [Fact]
    public void SerializeLayout_TreatsNullAsEmptyObject()
    {
        Assert.Equal("{}", EditorSettingsService.SerializeLayout(null));
    }

    // ---- In-memory fake repository (one row per user) ----

    private sealed class FakeRepo : IEditorPreferencesRepository
    {
        public EditorPreferences? Row { get; set; }
        public Dictionary<Guid, EditorPreferences> Rows { get; } = new();

        public Task<EditorPreferences?> GetByUserIdAsync(Guid userId, CancellationToken ct = default)
        {
            if (Row is not null && Row.UserId == userId)
                return Task.FromResult<EditorPreferences?>(Row);
            return Task.FromResult(Rows.TryGetValue(userId, out var r) ? r : null);
        }

        public Task<EditorPreferences> UpsertAsync(EditorPreferences preferences, CancellationToken ct = default)
        {
            if (Rows.TryGetValue(preferences.UserId, out var existing))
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
            Rows[preferences.UserId] = preferences;
            return Task.FromResult(preferences);
        }
    }
}
