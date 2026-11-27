namespace TerraformValidation.Application.Configuration;

/// <summary>
/// Settings for the infrastructure agent (bound from the <c>Agent</c> section).
/// The model is chosen in this order: <see cref="BaseUrl"/> (any OpenAI-compatible server, for example
/// Ollama at http://localhost:11434/v1), then <see cref="Provider"/> with <see cref="ApiKey"/>, then the
/// <c>Ai</c> section keys, then OPENAI_API_KEY / ANTHROPIC_API_KEY / DEEPSEEK_API_KEY / GEMINI_API_KEY
/// environment variables, then organization or personal keys saved in the UI.
/// </summary>
public class AgentConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>"anthropic", "openai", "deepseek", "gemini" or "openai-compatible".</summary>
    public string? Provider { get; set; }

    public string? Model { get; set; }
    public string? ApiKey { get; set; }

    /// <summary>OpenAI-compatible endpoint, for example http://localhost:11434/v1 (Ollama) or http://localhost:1234/v1 (LM Studio).</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Maximum model calls per user message before the agent stops.</summary>
    public int MaxSteps { get; set; } = 30;

    public int MaxTokens { get; set; } = 4096;
    public double Temperature { get; set; } = 0.1;
    public int RequestTimeoutSeconds { get; set; } = 180;

    /// <summary>Characters of a tool result passed back to the model.</summary>
    public int MaxToolResultChars { get; set; } = 12_000;

    /// <summary>Where sessions, watch settings and findings are stored. Defaults to %LOCALAPPDATA%/terraform-platform/agent.</summary>
    public string? DataDirectory { get; set; }

    /// <summary>How often the watcher looks for workspaces that are due for a check.</summary>
    public int WatchLoopSeconds { get; set; } = 30;

    public int DefaultWatchIntervalMinutes { get; set; } = 15;
}
