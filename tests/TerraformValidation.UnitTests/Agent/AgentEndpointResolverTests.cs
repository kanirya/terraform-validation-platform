using TerraformValidation.Application.Configuration;
using TerraformValidation.Infrastructure.Agent;

namespace TerraformValidation.UnitTests.Agent;

/// <summary>
/// The company key comes first in the agent's model selection, server settings are the fallback, the
/// personal key is last, and one company's key is never looked up for another company's workspace.
/// </summary>
public class AgentEndpointResolverTests
{
    private static readonly Guid OrgA = Guid.NewGuid();
    private static readonly Guid OrgB = Guid.NewGuid();
    private static readonly Guid OrgC = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static AgentEndpointResolver Resolver(FakeKeyVault vault, AgentConfig? agent = null, AiConfig? ai = null,
        Dictionary<string, string>? env = null, Guid? localOrganizationId = null) =>
        new(agent ?? new AgentConfig(), ai ?? new AiConfig { OpenAiApiKey = "", AnthropicApiKey = "" }, vault,
            k => env?.GetValueOrDefault(k), localOrganizationId);

    [Fact]
    public async Task CompanyKey_BeatsEveryServerSetting()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "openai")] = "company-openai";
        var resolver = Resolver(vault,
            new AgentConfig { BaseUrl = "http://localhost:11434/v1", Provider = "anthropic", ApiKey = "server-key", Model = "claude-x" },
            new AiConfig { AnthropicApiKey = "ai-anthropic", OpenAiApiKey = "ai-openai" },
            new() { ["OPENAI_API_KEY"] = "env-openai", ["ANTHROPIC_API_KEY"] = "env-anthropic" });

        var endpoint = await resolver.ResolveAsync(User, OrgA, default);

        Assert.NotNull(endpoint);
        Assert.Equal(("openai", "company-openai", AgentEndpointResolver.CompanyKeySource), (endpoint!.Provider, endpoint.ApiKey, endpoint.Source));
        Assert.Equal(("https://api.openai.com/v1", "gpt-6.2-sol"), (endpoint.BaseUrl, endpoint.Model));
    }

    [Fact]
    public async Task CompanyKey_UsesAgentModel_OnlyForTheSameProvider()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "openai")] = "company-openai";

        var same = await Resolver(vault, new AgentConfig { Provider = "openai", Model = "gpt-custom" }).ResolveAsync(User, OrgA, default);
        Assert.Equal("gpt-custom", same!.Model);

        var other = await Resolver(vault, new AgentConfig { Provider = "anthropic", Model = "claude-custom" }).ResolveAsync(User, OrgA, default);
        Assert.Equal(("openai", "gpt-6.2-sol"), (other!.Provider, other.Model));
    }

    [Fact]
    public async Task WithoutCompanyKey_ServerSettingsAreUsed()
    {
        var endpoint = await Resolver(new FakeKeyVault(), new AgentConfig { BaseUrl = "http://localhost:11434/v1", Model = "qwen3" })
            .ResolveAsync(User, OrgA, default);

        Assert.Equal("Agent:BaseUrl", endpoint!.Source);
    }

    [Fact]
    public async Task PersonalKey_ComesAfterServerKeys_AndAfterTheCompanyKey()
    {
        var vault = new FakeKeyVault();
        vault.UserKeys[(User, "deepseek")] = "personal-deepseek";

        var withEnv = await Resolver(vault, env: new() { ["OPENAI_API_KEY"] = "env-openai" }).ResolveAsync(User, OrgA, default);
        Assert.Equal(("env-openai", "OPENAI_API_KEY"), (withEnv!.ApiKey, withEnv.Source));

        var personalOnly = await Resolver(vault).ResolveAsync(User, OrgA, default);
        Assert.Equal(("deepseek", "personal-deepseek", AgentEndpointResolver.PersonalKeySource),
            (personalOnly!.Provider, personalOnly.ApiKey, personalOnly.Source));

        vault.OrgKeys[(OrgA, "gemini")] = "company-gemini";
        var withCompany = await Resolver(vault).ResolveAsync(User, OrgA, default);
        Assert.Equal(("company-gemini", AgentEndpointResolver.CompanyKeySource), (withCompany!.ApiKey, withCompany.Source));
    }

    [Fact]
    public async Task CompanyKeys_FollowTheProviderOrder_PreferredFirst()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "gemini")] = "company-gemini";
        vault.OrgKeys[(OrgA, "deepseek")] = "company-deepseek";

        var defaultOrder = await Resolver(vault).ResolveAsync(User, OrgA, default);
        Assert.Equal("deepseek", defaultOrder!.Provider);

        var preferred = await Resolver(vault, new AgentConfig { Provider = "gemini" }).ResolveAsync(User, OrgA, default);
        Assert.Equal(("gemini", "company-gemini"), (preferred!.Provider, preferred.ApiKey));
    }

    [Fact]
    public async Task CompanyKey_IsNeverUsedForAnotherCompany()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "openai")] = "company-a";

        Assert.Null(await Resolver(vault).ResolveAsync(User, OrgB, default));
        Assert.DoesNotContain(OrgA, vault.OrgLookups);
        Assert.All(vault.OrgLookups, org => Assert.Equal(OrgB, org));

        vault.OrgLookups.Clear();
        Assert.Null(await Resolver(vault).ResolveAsync(User, null, default)); // cloud mode: no org, no company key
        Assert.Empty(vault.OrgLookups);
    }

    [Fact]
    public async Task LocalMode_TheLocalOrganizationIsTheCompany_OnlyForWorkspacesWithoutAnOrganization()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(AgentEndpointResolver.LocalOrganizationId, "claude")] = "local-claude";
        var resolver = Resolver(vault, localOrganizationId: AgentEndpointResolver.LocalOrganizationId);

        var noOrg = await resolver.ResolveAsync(User, null, default);
        Assert.Equal(("anthropic", "local-claude", AgentEndpointResolver.CompanyKeySource), (noOrg!.Provider, noOrg.ApiKey, noOrg.Source));

        Assert.Null(await resolver.ResolveAsync(User, OrgC, default));
    }

    [Fact]
    public async Task CompanyKey_NeedsNoUserId()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "openai")] = "company-a";

        var endpoint = await Resolver(vault).ResolveAsync(null, OrgA, default);

        Assert.Equal(("company-a", AgentEndpointResolver.CompanyKeySource), (endpoint!.ApiKey, endpoint.Source));
    }

    [Fact]
    public async Task VaultFailure_FallsThroughToServerKeys()
    {
        var vault = new FakeKeyVault { Throw = true };
        vault.OrgKeys[(OrgA, "openai")] = "company-a";

        var endpoint = await Resolver(vault, env: new() { ["DEEPSEEK_API_KEY"] = "env-deepseek" }).ResolveAsync(User, OrgA, default);

        Assert.Equal(("env-deepseek", "DEEPSEEK_API_KEY"), (endpoint!.ApiKey, endpoint.Source));
    }

    // ---- through the runner ------------------------------------------------------------------

    [Fact]
    public async Task Session_ForTheCompanysWorkspace_UsesTheCompanyKey()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "openai")] = "key-a";
        using var h = new AgentHarness(modelConfigured: false, vault: vault);
        var session = h.Runner.CreateSession(h.WorkspaceId, OrgA, Guid.NewGuid().ToString(), AgentModes.Ask, AgentTargets.Aws, false, false);

        h.Runner.SendMessage(session, "hello");
        await h.WaitAsync(session);

        var endpoint = Assert.Single(h.Llm.Endpoints);
        Assert.Equal(("key-a", AgentEndpointResolver.CompanyKeySource), (endpoint.ApiKey, endpoint.Source));
    }

    [Fact]
    public async Task Session_ForAnotherCompanysWorkspace_DoesNotUseTheKey()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "openai")] = "key-a";
        using var h = new AgentHarness(modelConfigured: false, vault: vault);
        var session = h.Runner.CreateSession(h.WorkspaceId, OrgB, Guid.NewGuid().ToString(), AgentModes.Ask, AgentTargets.Aws, false, false);

        h.Runner.SendMessage(session, "hello");
        await h.WaitAsync(session);

        var error = session.Events.Last();
        Assert.Equal("error", error.Type);
        Assert.Equal(AgentEndpointResolver.NotConfiguredHint, error.Text);
        Assert.Empty(h.Llm.Calls);
    }
}
