namespace TerraformValidation.Application.Configuration;

public class AiConfig
{
    public string Provider { get; set; } = "openai"; // "openai" or "anthropic"
    public string OpenAiApiKey { get; set; } = "";
    public string OpenAiModel { get; set; } = "gpt-4o";
    public string AnthropicApiKey { get; set; } = "";
    public string AnthropicModel { get; set; } = "claude-sonnet-4-20250514";
    public bool Enabled { get; set; } = true;
    public int MaxTokens { get; set; } = 4096;
}
