using System.Text.Json.Nodes;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Infrastructure.Agent;

namespace TerraformValidation.UnitTests.Agent;

/// <summary>Request building and response parsing for the three tool-calling APIs, and model selection.</summary>
public class AgentLlmClientTests
{
    private static readonly List<AgentToolSpec> Tools = AgentToolbox.Specs.Take(2).ToList();

    private static List<AgentLlmMessage> Conversation() => new()
    {
        AgentLlmMessage.User("Fix main.tf"),
        new AgentLlmMessage
        {
            Role = "assistant",
            Text = "Reading files.",
            ToolCalls = new() { new("call_1", "read_file", "{\"path\":\"main.tf\"}", "{\"google\":{\"thought_signature\":\"sig\"}}"), new("call_2", "list_files", "{}") },
        },
        AgentLlmMessage.ToolResult("call_1", "content", false),
        AgentLlmMessage.ToolResult("call_2", "boom", true),
    };

    [Fact]
    public void Anthropic_GroupsToolResultsIntoOneUserMessage()
    {
        var endpoint = new AgentLlmEndpoint("anthropic", "claude-sonnet-5-5", "k", "https://api.anthropic.com/v1", "test");
        var body = AgentLlmClient.BuildAnthropicRequest(endpoint, "system", Conversation(), Tools, 1000, 0.1);

        Assert.Equal("system", body["system"]!.GetValue<string>());
        var messages = body["messages"]!.AsArray();
        Assert.Equal(3, messages.Count);
        var toolUse = messages[1]!["content"]!.AsArray();
        Assert.Equal("tool_use", toolUse[1]!["type"]!.GetValue<string>());
        Assert.Equal("main.tf", toolUse[1]!["input"]!["path"]!.GetValue<string>());
        var results = messages[2]!["content"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.Equal("call_2", results[1]!["tool_use_id"]!.GetValue<string>());
        Assert.True(results[1]!["is_error"]!.GetValue<bool>());
        Assert.NotNull(body["tools"]![0]!["input_schema"]);
    }

    [Fact]
    public void Anthropic_ParsesTextAndToolUse()
    {
        const string json = """{"content":[{"type":"text","text":"Let me look."},{"type":"tool_use","id":"toolu_1","name":"read_file","input":{"path":"a.tf"}}],"usage":{"input_tokens":12,"output_tokens":7}}""";
        var r = AgentLlmClient.ParseAnthropic(json);
        Assert.Equal("Let me look.", r.Text);
        var call = Assert.Single(r.ToolCalls);
        Assert.Equal("toolu_1", call.Id);
        Assert.Equal("a.tf", JsonNode.Parse(call.ArgumentsJson)!["path"]!.GetValue<string>());
        Assert.Equal(12, r.InputTokens);
    }

    [Fact]
    public void ChatCompletions_SendsToolCallsAndProviderData()
    {
        var endpoint = new AgentLlmEndpoint("gemini", "gemini-4-hydrogen", "k", "https://generativelanguage.googleapis.com/v1beta/openai", "test");
        var body = AgentLlmClient.BuildOpenAiRequest(endpoint, "system", Conversation(), Tools, 1000, 0.1);

        var messages = body["messages"]!.AsArray();
        Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
        var call = messages[2]!["tool_calls"]![0]!;
        Assert.Equal("read_file", call["function"]!["name"]!.GetValue<string>());
        Assert.Equal("sig", call["extra_content"]!["google"]!["thought_signature"]!.GetValue<string>());
        Assert.Equal("call_2", messages[4]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal("auto", body["tool_choice"]!.GetValue<string>());
    }

    [Fact]
    public void ChatCompletions_ParsesToolCalls_AndKeepsExtraContent()
    {
        const string json = """{"choices":[{"message":{"content":null,"tool_calls":[{"id":"c9","type":"function","function":{"name":"list_files","arguments":"{}"},"extra_content":{"google":{"thought_signature":"x"}}}]}}],"usage":{"prompt_tokens":3,"completion_tokens":4}}""";
        var r = AgentLlmClient.ParseOpenAi(json);
        Assert.Null(r.Text);
        var call = Assert.Single(r.ToolCalls);
        Assert.Equal("c9", call.Id);
        Assert.Contains("thought_signature", call.Extra);
    }

    [Fact]
    public void Responses_UsesFunctionCallItems_WithoutTemperature()
    {
        var endpoint = new AgentLlmEndpoint("openai", "gpt-6.2-sol", "k", "https://api.openai.com/v1", "test");
        Assert.True(AgentLlmClient.UsesResponsesApi(endpoint));
        Assert.False(AgentLlmClient.UsesResponsesApi(endpoint with { Provider = "openai-compatible", BaseUrl = "http://localhost:11434/v1" }));

        var body = AgentLlmClient.BuildResponsesRequest(endpoint, "system", Conversation(), Tools, 1000);
        Assert.Equal("system", body["instructions"]!.GetValue<string>());
        Assert.Null(body["temperature"]);
        Assert.False(body["store"]!.GetValue<bool>());
        var input = body["input"]!.AsArray();
        Assert.Contains(input, i => i!["type"]?.GetValue<string>() == "function_call" && i["call_id"]!.GetValue<string>() == "call_1");
        Assert.Contains(input, i => i!["type"]?.GetValue<string>() == "function_call_output" && i["call_id"]!.GetValue<string>() == "call_2");
        Assert.DoesNotContain(input, i => i!["id"] is not null);
        var tool = body["tools"]![0]!;
        Assert.Equal("function", tool["type"]!.GetValue<string>());
        Assert.False(tool["strict"]!.GetValue<bool>());
        Assert.NotNull(tool["parameters"]);
    }

    [Fact]
    public void Responses_ParsesMessagesAndFunctionCalls()
    {
        const string json = """{"output":[{"type":"reasoning","id":"rs_1","summary":[]},{"type":"function_call","id":"fc_1","call_id":"call_7","name":"read_file","arguments":"{\"path\":\"x.tf\"}"},{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Checking x.tf"}]}],"usage":{"input_tokens":20,"output_tokens":9}}""";
        var r = AgentLlmClient.ParseResponses(json);
        Assert.Equal("Checking x.tf", r.Text);
        var call = Assert.Single(r.ToolCalls);
        Assert.Equal("call_7", call.Id);
        Assert.Equal(9, r.OutputTokens);
    }

    // ---- model selection ---------------------------------------------------------------------

    private static AgentEndpointResolver Resolver(AgentConfig agent, AiConfig? ai = null, Dictionary<string, string>? env = null) =>
        new(agent, ai ?? new AiConfig { OpenAiApiKey = "", AnthropicApiKey = "" }, null, k => env?.GetValueOrDefault(k));

    [Fact]
    public async Task Resolver_PrefersBaseUrl_ThenAgentKey_ThenAiKeys_ThenEnvironment()
    {
        var local = await Resolver(new AgentConfig { BaseUrl = "http://localhost:11434/v1/", Model = "qwen3" }).ResolveAsync(null, null, default);
        Assert.Equal(("openai-compatible", "qwen3", "http://localhost:11434/v1"), (local!.Provider, local.Model, local.BaseUrl));

        var agentKey = await Resolver(new AgentConfig { Provider = "claude", ApiKey = "k1" }, env: new() { ["OPENAI_API_KEY"] = "e" }).ResolveAsync(null, null, default);
        Assert.Equal(("anthropic", "claude-sonnet-5-5", "k1"), (agentKey!.Provider, agentKey.Model, agentKey.ApiKey));

        var aiKey = await Resolver(new AgentConfig(), new AiConfig { Provider = "openai", OpenAiApiKey = "k2", OpenAiModel = "gpt-4o", AnthropicApiKey = "" }).ResolveAsync(null, null, default);
        Assert.Equal(("openai", "gpt-6.2-sol"), (aiKey!.Provider, aiKey.Model)); // the outdated default is replaced

        var env = await Resolver(new AgentConfig { Provider = "deepseek" }, env: new() { ["OPENAI_API_KEY"] = "e1", ["DEEPSEEK_API_KEY"] = "e2" }).ResolveAsync(null, null, default);
        Assert.Equal(("deepseek", "e2", "https://api.deepseek.com/v1"), (env!.Provider, env.ApiKey, env.BaseUrl));
    }

    [Fact]
    public async Task Resolver_ReturnsNull_WhenNothingIsConfiguredOrDisabled()
    {
        Assert.Null(await Resolver(new AgentConfig()).ResolveAsync(null, null, default));
        Assert.Null(await Resolver(new AgentConfig { Enabled = false, BaseUrl = "http://x" }).ResolveAsync(null, null, default));
    }
}
