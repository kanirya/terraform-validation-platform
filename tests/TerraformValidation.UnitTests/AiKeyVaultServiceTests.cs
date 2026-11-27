using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Persistence.Repositories;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// The key vault's organization-only and personal-only lookups, its status list and delete: keys stay
/// within their organization or user, and nothing but metadata leaves the vault through the list.
/// </summary>
public class AiKeyVaultServiceTests
{
    private static readonly Guid OrgA = Guid.NewGuid();
    private static readonly Guid OrgB = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private sealed class StubProvider : IModelProvider
    {
        public StubProvider(string id) => ProviderId = id;
        public string ProviderId { get; }
        public string DisplayName => ProviderId;
        public int MaxOutputTokens => 1;
        public Task<ModelChatResponse> SendAsync(ModelChatRequest request, string apiKey, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<bool> ValidateKeyAsync(string apiKey, CancellationToken ct = default) => Task.FromResult(true);
    }

    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"ai-key-vault-{Guid.NewGuid():N}")
            .Options);

    private static AiKeyVaultService Vault(PlatformDbContext db) =>
        new(new AiApiKeyRepository(db),
            new[] { "claude", "openai", "deepseek", "gemini" }.Select(id => (IModelProvider)new StubProvider(id)).ToList(),
            new ConfigurationBuilder().Build());

    [Fact]
    public async Task OrganizationKey_IsReturnedOnlyForItsOwnOrganization()
    {
        using var db = NewDb();
        var vault = Vault(db);
        await vault.StoreKeyAsync(OrgA, null, "openai", "sk-org-a");

        Assert.Equal("sk-org-a", await vault.GetOrganizationKeyAsync(OrgA, "openai"));
        Assert.Null(await vault.GetOrganizationKeyAsync(OrgB, "openai"));
        Assert.Null(await vault.GetOrganizationKeyAsync(OrgA, "claude"));
        Assert.Null(await vault.GetPersonalKeyAsync(User, "openai"));
    }

    [Fact]
    public async Task PersonalAndOrganizationKeys_StaySeparate()
    {
        using var db = NewDb();
        var vault = Vault(db);
        await vault.StoreKeyAsync(OrgA, null, "openai", "sk-org");
        await vault.StoreKeyAsync(null, User, "openai", "sk-personal");

        Assert.Equal("sk-org", await vault.GetOrganizationKeyAsync(OrgA, "openai"));
        Assert.Equal("sk-personal", await vault.GetPersonalKeyAsync(User, "openai"));
        Assert.Equal(2, db.AiApiKeys.Count());
    }

    [Fact]
    public async Task ListKeys_ReturnsMetadataOnly()
    {
        using var db = NewDb();
        var vault = Vault(db);
        await vault.StoreKeyAsync(OrgA, null, "openai", "sk-secret-openai-123");
        await vault.StoreKeyAsync(OrgA, null, "gemini", "sk-secret-gemini-456");
        await vault.StoreKeyAsync(OrgB, null, "claude", "sk-secret-claude-789");
        await vault.StoreKeyAsync(null, User, "deepseek", "sk-secret-deepseek-000");

        var org = await vault.ListKeysAsync(OrgA, null);
        Assert.Equal(new[] { "openai", "gemini" }, org.Select(k => k.ProviderId));
        Assert.All(org, k => Assert.Equal("organization", k.Scope));

        var personal = Assert.Single(await vault.ListKeysAsync(null, User));
        Assert.Equal(("deepseek", "personal"), (personal.ProviderId, personal.Scope));

        Assert.Empty(await vault.ListKeysAsync(null, null));

        var json = JsonSerializer.Serialize(org) + JsonSerializer.Serialize(personal);
        Assert.DoesNotContain("sk-secret", json);
    }

    [Fact]
    public async Task StoredKey_IsEncryptedAtRest()
    {
        using var db = NewDb();
        var vault = Vault(db);
        await vault.StoreKeyAsync(OrgA, null, "openai", "sk-plaintext-check");

        var row = Assert.Single(db.AiApiKeys);
        Assert.DoesNotContain("sk-plaintext-check", row.EncryptedKey);
    }

    [Fact]
    public async Task StoringTwice_ReplacesTheKeyInOneRow()
    {
        using var db = NewDb();
        var vault = Vault(db);
        await vault.StoreKeyAsync(OrgA, null, "openai", "sk-old");
        await vault.StoreKeyAsync(OrgA, null, "openai", "sk-new");

        Assert.Single(db.AiApiKeys);
        Assert.Equal("sk-new", await vault.GetOrganizationKeyAsync(OrgA, "openai"));
    }

    [Fact]
    public async Task DeleteKey_RemovesOnlyThatOrganizationsKey()
    {
        using var db = NewDb();
        var vault = Vault(db);
        await vault.StoreKeyAsync(OrgA, null, "openai", "sk-a");
        await vault.StoreKeyAsync(OrgB, null, "openai", "sk-b");

        Assert.True(await vault.DeleteKeyAsync(OrgA, null, "openai"));
        Assert.Null(await vault.GetOrganizationKeyAsync(OrgA, "openai"));
        Assert.Equal("sk-b", await vault.GetOrganizationKeyAsync(OrgB, "openai"));
        Assert.False(await vault.DeleteKeyAsync(OrgA, null, "openai"));
    }
}
