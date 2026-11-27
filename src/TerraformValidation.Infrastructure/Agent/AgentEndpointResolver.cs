using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Agent;

/// <summary>
/// Chooses the model the agent talks to. Order:
/// <list type="number">
/// <item><c>Agent:BaseUrl</c>: any OpenAI-compatible server (Ollama, LM Studio, vLLM), key optional;</item>
/// <item><c>Agent:Provider</c> with <c>Agent:ApiKey</c>;</item>
/// <item>the keys of the <c>Ai</c> section (used by the older AI features);</item>
/// <item>OPENAI_API_KEY, ANTHROPIC_API_KEY, DEEPSEEK_API_KEY, GEMINI_API_KEY environment variables;</item>
/// <item>the caller's personal key or the organization's key saved in the UI.</item>
/// </list>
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

    private readonly AgentConfig _agent;
    private readonly AiConfig _ai;
    private readonly IAiKeyVault? _vault;
    private readonly Func<string, string?> _env;

    public AgentEndpointResolver(IOptions<AgentConfig> agent, IOptions<AiConfig> ai, IAiKeyVault? vault = null)
        : this(agent.Value, ai.Value, vault, Environment.GetEnvironmentVariable) { }

    internal AgentEndpointResolver(AgentConfig agent, AiConfig ai, IAiKeyVault? vault, Func<string, string?> env)
    {
        _agent = agent;
        _ai = ai;
        _vault = vault;
        _env = env;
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

        // 1. A self-hosted or custom OpenAI-compatible server.
        if (!string.IsNullOrWhiteSpace(_agent.BaseUrl))
        {
            var provider = preferred is "" or "openai-compatible" ? "openai-compatible" : preferred;
            var model = !string.IsNullOrWhiteSpace(_agent.Model) ? _agent.Model!
                : Providers.TryGetValue(provider, out var p) ? p.Model : "llama3.1";
            return new AgentLlmEndpoint(provider, model, NullIfEmpty(_agent.ApiKey), _agent.BaseUrl!.TrimEnd('/'), "Agent:BaseUrl");
        }

        // 2. Agent:Provider + Agent:ApiKey.
        if (preferred != "" && preferred != "openai-compatible" && !string.IsNullOrWhiteSpace(_agent.ApiKey))
            return Build(preferred, _agent.ApiKey!, "Agent:ApiKey");

        // 3. Keys of the Ai section, preferred provider first.
        var aiCandidates = new List<(string Provider, string? Key)>
        {
            ("anthropic", _ai.AnthropicApiKey),
            ("openai", _ai.OpenAiApiKey),
        };
        if (NormalizeProvider(_ai.Provider) == "openai") aiCandidates.Reverse();
        foreach (var (provider, key) in Order(aiCandidates, preferred))
            if (!string.IsNullOrWhiteSpace(key))
                return Build(provider, key!, "Ai configuration", provider == "anthropic" ? _ai.AnthropicModel : _ai.OpenAiModel);

        // 4. Environment variables.
        foreach (var provider in Order(Providers.Keys.Select(k => (k, (string?)null)).ToList(), preferred).Select(c => c.Provider))
        {
            var key = _env(Providers[provider].EnvVar);
            if (!string.IsNullOrWhiteSpace(key))
                return Build(provider, key!, Providers[provider].EnvVar);
        }

        // 5. Personal or organization keys stored through the UI.
        if (_vault is not null && userId is not null)
        {
            foreach (var provider in Order(Providers.Keys.Select(k => (k, (string?)null)).ToList(), preferred).Select(c => c.Provider))
            {
                string? key;
                try { key = await _vault.ResolveKeyAsync(userId.Value, organizationId ?? Guid.Empty, Providers[provider].VaultId, ct); }
                catch { key = null; }
                if (!string.IsNullOrWhiteSpace(key))
                    return Build(provider, key!, "saved API key");
            }
        }
        return null;
    }

    public const string NotConfiguredHint =
        "No AI model is configured for the agent. Set Agent:Provider and Agent:ApiKey (anthropic, openai, deepseek or gemini), " +
        "set an ANTHROPIC_API_KEY / OPENAI_API_KEY / DEEPSEEK_API_KEY / GEMINI_API_KEY environment variable, save a key under " +
        "AI settings, or point Agent:BaseUrl at a local OpenAI-compatible server such as Ollama (http://localhost:11434/v1).";

    private AgentLlmEndpoint Build(string provider, string key, string source, string? legacyModel = null)
    {
        var defaults = Providers[provider];
        // Agent:Model wins; the Ai section's model only applies to its own key, and only if it is not an outdated default.
        var model = !string.IsNullOrWhiteSpace(_agent.Model) ? _agent.Model!
            : !string.IsNullOrWhiteSpace(legacyModel) && !IsOutdatedDefault(legacyModel!) ? legacyModel!
            : defaults.Model;
        return new AgentLlmEndpoint(provider, model, key, defaults.BaseUrl, source);
    }

    /// <summary>Model names that were the defaults of the older AI settings and no longer suit tool use.</summary>
    private static bool IsOutdatedDefault(string model) =>
        model is "gpt-4o" or "claude-sonnet-4-20250514";

    private static IEnumerable<(string Provider, string? Key)> Order(List<(string Provider, string? Key)> candidates, string preferred) =>
        candidates.OrderBy(c => c.Provider == preferred ? 0 : 1);

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
