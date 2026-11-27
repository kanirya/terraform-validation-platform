using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Agent;

/// <summary>
/// Chooses the model the agent talks to. Order:
/// <list type="number">
/// <item>the company key: the AI key saved for the workspace's organization (Settings → Company AI key).
/// In local mode a workspace without an organization uses the built-in "Local Development" organization;</item>
/// <item><c>Agent:BaseUrl</c>: any OpenAI-compatible server (Ollama, LM Studio, vLLM), key optional;</item>
/// <item><c>Agent:Provider</c> with <c>Agent:ApiKey</c>;</item>
/// <item>the keys of the <c>Ai</c> section (used by the older AI features);</item>
/// <item>OPENAI_API_KEY, ANTHROPIC_API_KEY, DEEPSEEK_API_KEY, GEMINI_API_KEY environment variables;</item>
/// <item>the caller's personal key saved in the UI.</item>
/// </list>
/// A company key is only ever looked up for the workspace's own organization, so one company's key is
/// never used for another company's workspaces.
/// </summary>
public sealed class AgentEndpointResolver
{
    public static readonly IReadOnlyDictionary<string, (string BaseUrl, string Model, string VaultId, string EnvVar)> Providers =
        new Dictionary<string, (string, string, string, string)>
        {
            ["anthropic"] = ("https://api.anthropic.com/v1", "claude-sonnet-5-5", "claude", "ANTHROPIC_API_KEY"),
            ["openai"] = ("https://api.openai.com/v1", "gpt-6.2-sol", "openai", "OPENAI_API_KEY"),
            ["deepseek"] = ("https://api.deepseek.com/v1", "deepseek-chat", "deepseek", "DEEPSEEK_API_KEY"),
            ["gemini"] = ("https://generativelanguage.googleapis.com/v1beta/openai", "gemini-4-hydrogen", "gemini", "GEMINI_API_KEY"),
        };

    public const string CompanyKeySource = "company key";
    public const string PersonalKeySource = "personal key";

    /// <summary>The built-in "Local Development" organization that acts as the company in local mode.</summary>
    public static readonly Guid LocalOrganizationId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly AgentConfig _agent;
    private readonly AiConfig _ai;
    private readonly IAiKeyVault? _vault;
    private readonly Func<string, string?> _env;
    private readonly Guid? _localOrganizationId;

    public AgentEndpointResolver(IOptions<AgentConfig> agent, IOptions<AiConfig> ai, IAiKeyVault? vault = null, IConfiguration? configuration = null)
        : this(agent.Value, ai.Value, vault, Environment.GetEnvironmentVariable,
            (configuration?["Platform:DeploymentMode"] ?? "cloud").Equals("local", StringComparison.OrdinalIgnoreCase) ? LocalOrganizationId : null) { }

    internal AgentEndpointResolver(AgentConfig agent, AiConfig ai, IAiKeyVault? vault, Func<string, string?> env, Guid? localOrganizationId = null)
    {
        _agent = agent;
        _ai = ai;
        _vault = vault;
        _env = env;
        _localOrganizationId = localOrganizationId;
    }

    public static string NormalizeProvider(string? provider) => provider?.Trim().ToLowerInvariant() switch
    {
        "claude" or "anthropic" => "anthropic",
        "openai" or "gpt" => "openai",
        "deepseek" => "deepseek",
        "gemini" or "google" => "gemini",
        "ollama" or "lmstudio" or "openai-compatible" or "local" => "openai-compatible",
        _ => "",
    };

    /// <summary>Returns the endpoint to use, or null when nothing is configured.</summary>
    public async Task<AgentLlmEndpoint?> ResolveAsync(Guid? userId, Guid? organizationId, CancellationToken ct)
    {
        if (!_agent.Enabled) return null;
        var preferred = NormalizeProvider(_agent.Provider);

        // 1. The company key of the workspace's organization. Needs no user id, so watcher sessions get it too.
        var companyOrg = organizationId ?? _localOrganizationId;
        if (_vault is not null && companyOrg is { } org && org != Guid.Empty)
        {
            // Background callers have no request, so row-level security must see this organization explicitly.
            using var orgScope = OrgContextAccessor.BeginScope(org);
            foreach (var provider in ProviderOrder(preferred))
            {
                string? key;
                try { key = await _vault.GetOrganizationKeyAsync(org, Providers[provider].VaultId, ct); }
                catch { key = null; }
                if (!string.IsNullOrWhiteSpace(key))
                    return BuildCompany(provider, key!);
            }
        }

        // 2. A self-hosted or custom OpenAI-compatible server.
        if (!string.IsNullOrWhiteSpace(_agent.BaseUrl))
        {
            var provider = preferred is "" or "openai-compatible" ? "openai-compatible" : preferred;
            var model = !string.IsNullOrWhiteSpace(_agent.Model) ? _agent.Model!
                : Providers.TryGetValue(provider, out var p) ? p.Model : "llama3.1";
            return new AgentLlmEndpoint(provider, model, NullIfEmpty(_agent.ApiKey), _agent.BaseUrl!.TrimEnd('/'), "Agent:BaseUrl");
        }

        // 3. Agent:Provider + Agent:ApiKey.
        if (preferred != "" && preferred != "openai-compatible" && !string.IsNullOrWhiteSpace(_agent.ApiKey))
            return Build(preferred, _agent.ApiKey!, "Agent:ApiKey");

        // 4. Keys of the Ai section, preferred provider first.
        var aiCandidates = new List<(string Provider, string? Key)>
        {
            ("anthropic", _ai.AnthropicApiKey),
            ("openai", _ai.OpenAiApiKey),
        };
        if (NormalizeProvider(_ai.Provider) == "openai") aiCandidates.Reverse();
        foreach (var (provider, key) in Order(aiCandidates, preferred))
            if (!string.IsNullOrWhiteSpace(key))
                return Build(provider, key!, "Ai configuration", provider == "anthropic" ? _ai.AnthropicModel : _ai.OpenAiModel);

        // 5. Environment variables.
        foreach (var provider in ProviderOrder(preferred))
        {
            var key = _env(Providers[provider].EnvVar);
            if (!string.IsNullOrWhiteSpace(key))
                return Build(provider, key!, Providers[provider].EnvVar);
        }

        // 6. The caller's personal key saved through the UI.
        if (_vault is not null && userId is not null)
        {
            foreach (var provider in ProviderOrder(preferred))
            {
                string? key;
                try { key = await _vault.GetPersonalKeyAsync(userId.Value, Providers[provider].VaultId, ct); }
                catch { key = null; }
                if (!string.IsNullOrWhiteSpace(key))
                    return Build(provider, key!, PersonalKeySource);
            }
        }
        return null;
    }

    public const string NotConfiguredHint =
        "No AI model is configured for the agent. An organization admin can save the company's AI key under Settings → Company AI key. " +
        "Or, on the server: set Agent:Provider and Agent:ApiKey (anthropic, openai, deepseek or gemini), " +
        "set an ANTHROPIC_API_KEY / OPENAI_API_KEY / DEEPSEEK_API_KEY / GEMINI_API_KEY environment variable, " +
        "or point Agent:BaseUrl at a local OpenAI-compatible server such as Ollama (http://localhost:11434/v1).";

    private AgentLlmEndpoint Build(string provider, string key, string source, string? legacyModel = null)
    {
        var defaults = Providers[provider];
        // Agent:Model wins; the Ai section's model only applies to its own key, and only if it is not an outdated default.
        var model = !string.IsNullOrWhiteSpace(_agent.Model) ? _agent.Model!
            : !string.IsNullOrWhiteSpace(legacyModel) && !IsOutdatedDefault(legacyModel!) ? legacyModel!
            : defaults.Model;
        return new AgentLlmEndpoint(provider, model, key, defaults.BaseUrl, source);
    }

    /// <summary>
    /// A company key uses the provider's default model. <c>Agent:Model</c> only applies when <c>Agent:Provider</c>
    /// names the same provider, so a server model name for another provider is never sent with a company key.
    /// </summary>
    private AgentLlmEndpoint BuildCompany(string provider, string key)
    {
        var defaults = Providers[provider];
        var model = NormalizeProvider(_agent.Provider) == provider && !string.IsNullOrWhiteSpace(_agent.Model)
            ? _agent.Model!
            : defaults.Model;
        return new AgentLlmEndpoint(provider, model, key, defaults.BaseUrl, CompanyKeySource);
    }

    /// <summary>Model names that were the defaults of the older AI settings and no longer suit tool use.</summary>
    private static bool IsOutdatedDefault(string model) =>
        model is "gpt-4o" or "claude-sonnet-4-20250514";

    /// <summary>All providers, the <c>Agent:Provider</c> one first, then anthropic, openai, deepseek, gemini.</summary>
    private static IEnumerable<string> ProviderOrder(string preferred) =>
        Order(Providers.Keys.Select(k => (k, (string?)null)).ToList(), preferred).Select(c => c.Provider);

    private static IEnumerable<(string Provider, string? Key)> Order(List<(string Provider, string? Key)> candidates, string preferred) =>
        candidates.OrderBy(c => c.Provider == preferred ? 0 : 1);

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
