using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;
using Xunit;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 3: AI Model Preference Resolution Chain
///
/// For any user making an AI chat request, the system SHALL resolve the model provider by
/// checking (in order): workspace-level preference, user-level preference, org-level default.
/// The resolved provider SHALL only be usable if a valid API key exists (personal key taking
/// priority over org key), and providers without any configured key SHALL be excluded from the
/// available models list.
///
/// Component under test: AiChatService (Infrastructure), backed by the real AiKeyVaultService so
/// personal-over-org key priority is genuinely exercised.
///
/// Validates: Requirements 10.3, 10.4, 10.5, 11.5, 11.7
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "3: AI Model Preference Resolution Chain")]
public class AiModelPreferenceResolutionPropertyTests
{
    // Fixed provider registry, order matters: the first entry is the ultimate fallback.
    private static readonly string[] ProviderIds = { "claude", "openai", "deepseek", "gemini" };

    private static List<IModelProvider> BuildProviders()
        => ProviderIds.Select(id => (IModelProvider)new FakeModelProvider(id)).ToList();

    private static IConfiguration BuildConfig(string? orgDefault)
    {
        var values = new Dictionary<string, string?>();
        if (orgDefault is not null)
            values["Platform:Ai:DefaultProvider"] = orgDefault;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    // ---------------------------------------------------------------------
    // Property 3a: Resolution order workspace -> user -> org default -> first
    // Validates: Requirements 10.4, 10.5
    // ---------------------------------------------------------------------
    [Property(MaxTest = 200)]
    [Trait("Category", "PropertyBasedTest")]
    public Property ProviderIsResolvedFollowingThePreferenceChain()
    {
        return Prop.ForAll(ResolutionArbitraries.Scenario(), scenario =>
        {
            var providers = BuildProviders();
            var userId = Guid.NewGuid();
            var orgId = Guid.NewGuid();
            var workspaceId = Guid.NewGuid();

            var preferenceRepo = new FakePreferenceRepository();
            if (scenario.WorkspacePref is not null)
                preferenceRepo.Set(userId, workspaceId, scenario.WorkspacePref);
            if (scenario.UserPref is not null)
                preferenceRepo.Set(userId, null, scenario.UserPref);

            // Every provider has an org-level key so key resolution never blocks the flow;
            // this isolates the preference-chain behaviour under test.
            var apiKeyRepo = new FakeApiKeyRepository();
            var keyVault = new AiKeyVaultService(apiKeyRepo, providers, BuildConfig(null));
            foreach (var id in ProviderIds)
                keyVault.StoreKeyAsync(orgId, null, id, $"org-{id}").GetAwaiter().GetResult();

            var workspaceRepo = new FakeWorkspaceRepository(new WorkspaceEntity
            {
                Id = workspaceId,
                Name = "ws",
                OrganizationId = orgId
            });

            var service = new AiChatService(
                providers,
                keyVault,
                preferenceRepo,
                new FakeConversationRepository(),
                workspaceRepo,
                BuildConfig(scenario.OrgDefault),
                NullLogger<AiChatService>.Instance);

            // No explicit provider id -> the service must apply the resolution chain.
            var response = service.ChatAsync(userId, workspaceId, "hello", null)
                .GetAwaiter().GetResult();

            var expected = ExpectedResolvedProvider(scenario);
            return (response.ProviderId == expected)
                .Label($"scenario={scenario} expected={expected} actual={response.ProviderId}");
        });
    }

    /// <summary>
    /// Independent oracle derived from the specification chain:
    /// workspace preference -> user preference -> org-level default (only if it names a
    /// registered provider) -> first registered provider.
    /// </summary>
    private static string ExpectedResolvedProvider(ResolutionScenario s)
    {
        if (s.WorkspacePref is not null) return s.WorkspacePref;
        if (s.UserPref is not null) return s.UserPref;
        if (s.OrgDefault is not null && ProviderIds.Contains(s.OrgDefault)) return s.OrgDefault;
        return ProviderIds[0];
    }

    // ---------------------------------------------------------------------
    // Property 3b: Available-models exclusion + personal-over-org key priority
    // Validates: Requirements 10.3, 11.5, 11.7
    // ---------------------------------------------------------------------
    [Property(MaxTest = 200)]
    [Trait("Category", "PropertyBasedTest")]
    public Property AvailableModelsExcludeKeylessProvidersAndPersonalKeysWin()
    {
        return Prop.ForAll(ResolutionArbitraries.KeyLayout(), layout =>
        {
            var providers = BuildProviders();
            var userId = Guid.NewGuid();
            var orgId = Guid.NewGuid();

            var apiKeyRepo = new FakeApiKeyRepository();
            var keyVault = new AiKeyVaultService(apiKeyRepo, providers, BuildConfig(null));

            // Seed personal and/or org keys per provider according to the generated layout.
            for (var i = 0; i < ProviderIds.Length; i++)
            {
                var id = ProviderIds[i];
                if (layout.HasPersonal[i])
                    keyVault.StoreKeyAsync(null, userId, id, $"personal-{id}").GetAwaiter().GetResult();
                if (layout.HasOrg[i])
                    keyVault.StoreKeyAsync(orgId, null, id, $"org-{id}").GetAwaiter().GetResult();
            }

            var service = new AiChatService(
                providers,
                keyVault,
                new FakePreferenceRepository(),
                new FakeConversationRepository(),
                new FakeWorkspaceRepository(new WorkspaceEntity { Id = Guid.NewGuid(), Name = "ws", OrganizationId = orgId }),
                BuildConfig(null),
                NullLogger<AiChatService>.Instance);

            var available = service.GetAvailableModelsAsync(userId, orgId)
                .GetAwaiter().GetResult();

            // Expected available set: providers that have at least one key (personal OR org).
            var expectedAvailable = new HashSet<string>();
            for (var i = 0; i < ProviderIds.Length; i++)
                if (layout.HasPersonal[i] || layout.HasOrg[i])
                    expectedAvailable.Add(ProviderIds[i]);

            var actualAvailable = available.Select(m => m.ProviderId).ToHashSet();

            var setMatches = actualAvailable.SetEquals(expectedAvailable);
            var allMarkedAvailable = available.All(m => m.IsAvailable);

            // Personal-over-org priority: whenever a personal key exists it must be the one
            // resolved; otherwise the org key (if any) is used; otherwise null.
            var priorityHolds = true;
            for (var i = 0; i < ProviderIds.Length; i++)
            {
                var id = ProviderIds[i];
                var resolved = keyVault.ResolveKeyAsync(userId, orgId, id).GetAwaiter().GetResult();
                string? expectedKey =
                    layout.HasPersonal[i] ? $"personal-{id}" :
                    layout.HasOrg[i] ? $"org-{id}" :
                    null;
                if (resolved != expectedKey) { priorityHolds = false; break; }
            }

            return (setMatches && allMarkedAvailable && priorityHolds)
                .Label($"layout={layout} expected={string.Join(",", expectedAvailable)} actual={string.Join(",", actualAvailable)}");
        });
    }
}

// ---- Scenario models & generators ----

public sealed record ResolutionScenario(string? WorkspacePref, string? UserPref, string? OrgDefault)
{
    public override string ToString()
        => $"ws={WorkspacePref ?? "-"}, user={UserPref ?? "-"}, org={OrgDefault ?? "-"}";
}

public sealed record KeyLayoutScenario(bool[] HasPersonal, bool[] HasOrg)
{
    public override string ToString()
        => $"personal=[{string.Join(",", HasPersonal)}], org=[{string.Join(",", HasOrg)}]";
}

public static class ResolutionArbitraries
{
    private static readonly string[] Providers = { "claude", "openai", "deepseek", "gemini" };

    // A preference/default slot: either unset (null) or one of the registered providers.
    private static Gen<string?> OptionalProviderGen()
        => Gen.Elements<string?>(null, "claude", "openai", "deepseek", "gemini");

    // Org default may also be an unrecognised provider id, which must fall through to the
    // first registered provider per the spec.
    private static Gen<string?> OptionalOrgDefaultGen()
        => Gen.Elements<string?>(null, "claude", "openai", "deepseek", "gemini", "unknown-provider");

    public static Arbitrary<ResolutionScenario> Scenario()
    {
        var gen =
            from ws in OptionalProviderGen()
            from user in OptionalProviderGen()
            from org in OptionalOrgDefaultGen()
            select new ResolutionScenario(ws, user, org);
        return Arb.From(gen);
    }

    public static Arbitrary<KeyLayoutScenario> KeyLayout()
    {
        var boolArrayGen =
            from a in Gen.Elements(true, false)
            from b in Gen.Elements(true, false)
            from c in Gen.Elements(true, false)
            from d in Gen.Elements(true, false)
            select new[] { a, b, c, d };

        var gen =
            from personal in boolArrayGen
            from org in boolArrayGen
            select new KeyLayoutScenario(personal, org);
        return Arb.From(gen);
    }
}

// ---- In-memory fakes (no mocking framework) ----

internal sealed class FakeModelProvider : IModelProvider
{
    public FakeModelProvider(string providerId) => ProviderId = providerId;

    public string ProviderId { get; }
    public string DisplayName => ProviderId;
    public int MaxOutputTokens => 8192;

    public Task<ModelChatResponse> SendAsync(ModelChatRequest request, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new ModelChatResponse("ok", ProviderId, 1));

    public Task<bool> ValidateKeyAsync(string apiKey, CancellationToken ct = default)
        => Task.FromResult(true);
}

internal sealed class FakePreferenceRepository : IAiModelPreferenceRepository
{
    // Keyed by (userId, workspaceId?) -> preference.
    private readonly Dictionary<(Guid, Guid?), AiModelPreference> _prefs = new();

    public void Set(Guid userId, Guid? workspaceId, string providerId)
        => _prefs[(userId, workspaceId)] = new AiModelPreference
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            WorkspaceId = workspaceId,
            ProviderId = providerId
        };

    public Task<AiModelPreference?> GetAsync(Guid userId, Guid? workspaceId, CancellationToken ct = default)
        => Task.FromResult(_prefs.TryGetValue((userId, workspaceId), out var p) ? p : null);

    public Task<AiModelPreference> UpsertAsync(AiModelPreference preference, CancellationToken ct = default)
    {
        _prefs[(preference.UserId, preference.WorkspaceId)] = preference;
        return Task.FromResult(preference);
    }
}

internal sealed class FakeConversationRepository : IAiConversationRepository
{
    private readonly List<AiConversationMessage> _messages = new();

    public Task<List<AiConversationMessage>> GetHistoryAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
        => Task.FromResult(_messages
            .Where(m => m.UserId == userId && m.WorkspaceId == workspaceId)
            .OrderBy(m => m.Timestamp)
            .ToList());

    public Task AddMessageAsync(AiConversationMessage message, CancellationToken ct = default)
    {
        _messages.Add(message);
        return Task.CompletedTask;
    }

    public Task ClearHistoryAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
    {
        _messages.RemoveAll(m => m.UserId == userId && m.WorkspaceId == workspaceId);
        return Task.CompletedTask;
    }
}

internal sealed class FakeWorkspaceRepository : IWorkspaceRepository
{
    private readonly WorkspaceEntity _workspace;
    public FakeWorkspaceRepository(WorkspaceEntity workspace) => _workspace = workspace;

    public Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default)
        => Task.FromResult(workspace);

    public Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult<WorkspaceEntity?>(id == _workspace.Id ? _workspace : null);

    public Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default)
        => Task.FromResult(new List<WorkspaceEntity> { _workspace });

    public Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default) => Task.CompletedTask;

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;

    public Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default)
        => Task.FromResult(_workspace.Name == name);
}

internal sealed class FakeApiKeyRepository : IAiApiKeyRepository
{
    private readonly Dictionary<(Guid userId, string provider), AiApiKey> _userKeys = new();
    private readonly Dictionary<(Guid orgId, string provider), AiApiKey> _orgKeys = new();

    public Task<AiApiKey?> GetOrgKeyAsync(Guid orgId, string providerId, CancellationToken ct = default)
        => Task.FromResult(_orgKeys.TryGetValue((orgId, providerId), out var k) ? k : null);

    public Task<AiApiKey?> GetUserKeyAsync(Guid userId, string providerId, CancellationToken ct = default)
        => Task.FromResult(_userKeys.TryGetValue((userId, providerId), out var k) ? k : null);

    public Task<List<AiApiKey>> GetAllForOrgAsync(Guid orgId, CancellationToken ct = default)
        => Task.FromResult(_orgKeys.Values.Where(k => k.OrganizationId == orgId).ToList());

    public Task<AiApiKey> UpsertAsync(AiApiKey key, CancellationToken ct = default)
    {
        if (key.UserId is Guid uid)
            _userKeys[(uid, key.ProviderId)] = key;
        else if (key.OrganizationId is Guid oid)
            _orgKeys[(oid, key.ProviderId)] = key;
        return Task.FromResult(key);
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
}
