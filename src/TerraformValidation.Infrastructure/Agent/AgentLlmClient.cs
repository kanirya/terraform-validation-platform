using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Infrastructure.Agent;

/// <param name="Extra">Provider data that must be sent back with the call (Gemini's thought signature in <c>extra_content</c>).</param>
public sealed record AgentToolCall(string Id, string Name, string ArgumentsJson, string? Extra = null);

/// <summary>One message of the agent transcript, independent of the AI provider.</summary>
public sealed class AgentLlmMessage
{
    public required string Role { get; init; } // "user", "assistant" or "tool"
    public string? Text { get; init; }
    public List<AgentToolCall>? ToolCalls { get; init; }
    public string? ToolCallId { get; init; }
    public bool IsError { get; init; }

    public static AgentLlmMessage User(string text) => new() { Role = "user", Text = text };
    public static AgentLlmMessage ToolResult(string toolCallId, string content, bool isError) =>
        new() { Role = "tool", ToolCallId = toolCallId, Text = content, IsError = isError };
}

public sealed record AgentToolSpec(string Name, string Description, JsonObject Parameters);

public sealed record AgentLlmResponse(string? Text, List<AgentToolCall> ToolCalls, int InputTokens, int OutputTokens);

/// <param name="Provider">"anthropic" or an OpenAI-compatible provider ("openai", "deepseek", "gemini", "openai-compatible").</param>
/// <param name="Source">Where the key or endpoint came from, shown to the user.</param>
public sealed record AgentLlmEndpoint(string Provider, string Model, string? ApiKey, string BaseUrl, string Source);

public sealed class AgentLlmException : Exception
{
    public HttpStatusCode? StatusCode { get; }
    public AgentLlmException(string message, HttpStatusCode? statusCode = null) : base(message) => StatusCode = statusCode;
}

public interface IAgentLlmClient
{
    Task<AgentLlmResponse> CompleteAsync(
        AgentLlmEndpoint endpoint, string systemPrompt, IReadOnlyList<AgentLlmMessage> messages,
        IReadOnlyList<AgentToolSpec> tools, int maxTokens, double temperature, CancellationToken ct);
}

/// <summary>
/// Tool-calling chat client for Anthropic Messages, the OpenAI Responses API, and OpenAI-compatible
/// Chat Completions (DeepSeek, Gemini's OpenAI endpoint, Ollama, LM Studio). Retries rate limits and
/// server errors with backoff.
/// </summary>
public sealed class AgentLlmClient : IAgentLlmClient
{
    public const string HttpClientName = "AgentLlm";
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    private readonly IHttpClientFactory _http;
    private readonly ILogger<AgentLlmClient> _logger;

    public AgentLlmClient(IHttpClientFactory http, ILogger<AgentLlmClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<AgentLlmResponse> CompleteAsync(
        AgentLlmEndpoint endpoint, string systemPrompt, IReadOnlyList<AgentLlmMessage> messages,
        IReadOnlyList<AgentToolSpec> tools, int maxTokens, double temperature, CancellationToken ct)
    {
        var anthropic = endpoint.Provider == "anthropic";
        var responses = UsesResponsesApi(endpoint);
        var body = anthropic
            ? BuildAnthropicRequest(endpoint, systemPrompt, messages, tools, maxTokens, temperature)
            : responses
                ? BuildResponsesRequest(endpoint, systemPrompt, messages, tools, maxTokens)
                : BuildOpenAiRequest(endpoint, systemPrompt, messages, tools, maxTokens, temperature);
        var url = endpoint.BaseUrl.TrimEnd('/') + (anthropic ? "/messages" : responses ? "/responses" : "/chat/completions");
        var payload = body.ToJsonString(Json);

        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            if (anthropic)
            {
                request.Headers.Add("x-api-key", endpoint.ApiKey);
                request.Headers.Add("anthropic-version", "2023-06-01");
            }
            else if (!string.IsNullOrEmpty(endpoint.ApiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.ApiKey);
            }

            var client = _http.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);

            if (response.IsSuccessStatusCode)
                return anthropic ? ParseAnthropic(text) : responses ? ParseResponses(text) : ParseOpenAi(text);

            var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (retryable && attempt < 4)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
                _logger.LogWarning("AI provider returned {Status}; retrying in {Delay}s", (int)response.StatusCode, delay.TotalSeconds);
                await Task.Delay(delay, ct);
                continue;
            }

            throw new AgentLlmException(DescribeError(endpoint, response.StatusCode, text), response.StatusCode);
        }
    }

    private static string DescribeError(AgentLlmEndpoint endpoint, HttpStatusCode status, string body)
    {
        string? message = null;
        try
        {
            var node = JsonNode.Parse(body);
            message = node?["error"]?["message"]?.GetValue<string>() ?? node?["error"]?.ToString() ?? node?["message"]?.GetValue<string>();
        }
        catch { /* not JSON */ }
        message ??= body.Length > 300 ? body[..300] : body;
        var hint = status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => " Check the API key.",
            HttpStatusCode.NotFound => $" Check the model name ('{endpoint.Model}') and base URL.",
            HttpStatusCode.TooManyRequests => " The provider's rate limit or quota was reached.",
            _ => "",
        };
        return AiContextRedactor.Scrub($"{endpoint.Provider} returned {(int)status}: {message}.{hint}");
    }

    // ------------------------------------------------------------------------------------------
    // OpenAI-compatible
    // ------------------------------------------------------------------------------------------

    internal static JsonObject BuildOpenAiRequest(AgentLlmEndpoint endpoint, string systemPrompt, IReadOnlyList<AgentLlmMessage> messages,
        IReadOnlyList<AgentToolSpec> tools, int maxTokens, double temperature)
    {
        var list = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = systemPrompt } };
        foreach (var m in messages)
        {
            switch (m.Role)
            {
                case "user":
                    list.Add(new JsonObject { ["role"] = "user", ["content"] = m.Text ?? "" });
                    break;
                case "assistant":
                    var assistant = new JsonObject { ["role"] = "assistant", ["content"] = m.Text ?? "" };
                    if (m.ToolCalls is { Count: > 0 })
                    {
                        var calls = new JsonArray();
                        foreach (var call in m.ToolCalls)
                        {
                            var callNode = new JsonObject
                            {
                                ["id"] = call.Id,
                                ["type"] = "function",
                                ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.ArgumentsJson },
                            };
                            if (call.Extra is not null)
                            {
                                try { callNode["extra_content"] = JsonNode.Parse(call.Extra); }
                                catch (JsonException) { /* drop unreadable provider data */ }
                            }
                            calls.Add(callNode);
                        }
                        assistant["tool_calls"] = calls;
                    }
                    list.Add(assistant);
                    break;
                case "tool":
                    list.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId, ["content"] = m.Text ?? "" });
                    break;
            }
        }

        var toolArray = new JsonArray();
        foreach (var t in tools)
            toolArray.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Parameters.DeepClone() },
            });

        var body = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["messages"] = list,
            ["max_tokens"] = maxTokens,
            ["temperature"] = temperature,
        };
        if (toolArray.Count > 0)
        {
            body["tools"] = toolArray;
            body["tool_choice"] = "auto";
        }
        return body;
    }

    internal static AgentLlmResponse ParseOpenAi(string json)
    {
        var root = JsonNode.Parse(json) ?? throw new AgentLlmException("Empty response from the AI provider");
        var message = root["choices"]?[0]?["message"] ?? throw new AgentLlmException("The AI provider returned no message");
        var text = message["content"]?.GetValueKind() == JsonValueKind.String ? message["content"]!.GetValue<string>() : null;
        var calls = new List<AgentToolCall>();
        if (message["tool_calls"] is JsonArray toolCalls)
        {
            foreach (var call in toolCalls)
            {
                var fn = call?["function"];
                if (fn is null) continue;
                var args = fn["arguments"];
                var argsJson = args is null ? "{}" : args.GetValueKind() == JsonValueKind.String ? args.GetValue<string>() : args.ToJsonString();
                calls.Add(new AgentToolCall(
                    call!["id"]?.GetValue<string>() is { Length: > 0 } id ? id : "call_" + Guid.NewGuid().ToString("N")[..12],
                    fn["name"]?.GetValue<string>() ?? "",
                    string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson,
                    call["extra_content"]?.ToJsonString()));
            }
        }
        var usage = root["usage"];
        return new AgentLlmResponse(text, calls,
            usage?["prompt_tokens"]?.GetValue<int>() ?? 0,
            usage?["completion_tokens"]?.GetValue<int>() ?? 0);
    }

    // ------------------------------------------------------------------------------------------
    // OpenAI Responses API (current OpenAI models call tools through /responses)
    // ------------------------------------------------------------------------------------------

    /// <summary>OpenAI's own API uses the Responses API; other OpenAI-compatible servers use Chat Completions.</summary>
    internal static bool UsesResponsesApi(AgentLlmEndpoint endpoint) =>
        endpoint.Provider == "openai" &&
        endpoint.BaseUrl.Contains("api.openai.com", StringComparison.OrdinalIgnoreCase);

    internal static JsonObject BuildResponsesRequest(AgentLlmEndpoint endpoint, string systemPrompt, IReadOnlyList<AgentLlmMessage> messages,
        IReadOnlyList<AgentToolSpec> tools, int maxTokens)
    {
        var input = new JsonArray();
        foreach (var m in messages)
        {
            switch (m.Role)
            {
                case "user":
                    input.Add(new JsonObject { ["role"] = "user", ["content"] = m.Text ?? "" });
                    break;
                case "assistant":
                    if (!string.IsNullOrWhiteSpace(m.Text))
                        input.Add(new JsonObject { ["role"] = "assistant", ["content"] = m.Text });
                    // Function calls are sent without their server-side item id, so no stored reasoning item is required.
                    foreach (var call in m.ToolCalls ?? new())
                        input.Add(new JsonObject
                        {
                            ["type"] = "function_call",
                            ["call_id"] = call.Id,
                            ["name"] = call.Name,
                            ["arguments"] = call.ArgumentsJson,
                        });
                    break;
                case "tool":
                    input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = m.ToolCallId, ["output"] = m.Text ?? "" });
                    break;
            }
        }

        var toolArray = new JsonArray();
        foreach (var t in tools)
            toolArray.Add(new JsonObject
            {
                ["type"] = "function",
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["parameters"] = t.Parameters.DeepClone(),
                // Strict mode needs every property to be required; the agent's schemas have optional properties.
                ["strict"] = false,
            });

        // No temperature: current OpenAI reasoning models reject a custom value.
        var body = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["instructions"] = systemPrompt,
            ["input"] = input,
            ["max_output_tokens"] = maxTokens,
            ["store"] = false,
        };
        if (toolArray.Count > 0) body["tools"] = toolArray;
        return body;
    }

    internal static AgentLlmResponse ParseResponses(string json)
    {
        var root = JsonNode.Parse(json) ?? throw new AgentLlmException("Empty response from the AI provider");
        if (root["error"] is JsonObject error && error["message"] is not null)
            throw new AgentLlmException("openai: " + error["message"]!.GetValue<string>());

        var text = new StringBuilder();
        var calls = new List<AgentToolCall>();
        foreach (var item in root["output"] as JsonArray ?? new JsonArray())
        {
            var type = item?["type"]?.GetValue<string>();
            if (type == "message")
            {
                foreach (var part in item!["content"] as JsonArray ?? new JsonArray())
                {
                    if (part?["type"]?.GetValue<string>() is not ("output_text" or "text")) continue;
                    if (text.Length > 0) text.Append('\n');
                    text.Append(part["text"]?.GetValue<string>());
                }
            }
            else if (type == "function_call")
            {
                var args = item!["arguments"];
                var argsJson = args is null ? "{}" : args.GetValueKind() == JsonValueKind.String ? args.GetValue<string>() : args.ToJsonString();
                calls.Add(new AgentToolCall(
                    item["call_id"]?.GetValue<string>() ?? item["id"]?.GetValue<string>() ?? "call_" + Guid.NewGuid().ToString("N")[..12],
                    item["name"]?.GetValue<string>() ?? "",
                    string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson));
            }
        }
        if (text.Length == 0 && calls.Count == 0 && root["output_text"]?.GetValueKind() == JsonValueKind.String)
            text.Append(root["output_text"]!.GetValue<string>());

        var usage = root["usage"];
        return new AgentLlmResponse(text.Length == 0 ? null : text.ToString(), calls,
            usage?["input_tokens"]?.GetValue<int>() ?? 0,
            usage?["output_tokens"]?.GetValue<int>() ?? 0);
    }

    // ------------------------------------------------------------------------------------------
    // Anthropic
    // ------------------------------------------------------------------------------------------

    internal static JsonObject BuildAnthropicRequest(AgentLlmEndpoint endpoint, string systemPrompt, IReadOnlyList<AgentLlmMessage> messages,
        IReadOnlyList<AgentToolSpec> tools, int maxTokens, double temperature)
    {
        var list = new JsonArray();
        JsonArray? pendingResults = null;

        void FlushResults()
        {
            if (pendingResults is null) return;
            list.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });
            pendingResults = null;
        }

        foreach (var m in messages)
        {
            if (m.Role == "tool")
            {
                // Consecutive tool results must be sent together in one user message.
                pendingResults ??= new JsonArray();
                pendingResults.Add(new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = m.ToolCallId,
                    ["content"] = m.Text ?? "",
                    ["is_error"] = m.IsError,
                });
                continue;
            }
            FlushResults();
            if (m.Role == "user")
            {
                list.Add(new JsonObject { ["role"] = "user", ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = m.Text ?? "" } } });
            }
            else if (m.Role == "assistant")
            {
                var content = new JsonArray();
                if (!string.IsNullOrWhiteSpace(m.Text))
                    content.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
                foreach (var call in m.ToolCalls ?? new())
                {
                    JsonNode input;
                    try { input = JsonNode.Parse(call.ArgumentsJson) ?? new JsonObject(); }
                    catch (JsonException) { input = new JsonObject(); }
                    content.Add(new JsonObject { ["type"] = "tool_use", ["id"] = call.Id, ["name"] = call.Name, ["input"] = input });
                }
                if (content.Count == 0) content.Add(new JsonObject { ["type"] = "text", ["text"] = "(no text)" });
                list.Add(new JsonObject { ["role"] = "assistant", ["content"] = content });
            }
        }
        FlushResults();

        var toolArray = new JsonArray();
        foreach (var t in tools)
            toolArray.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["input_schema"] = t.Parameters.DeepClone() });

        var body = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["max_tokens"] = maxTokens,
            ["temperature"] = temperature,
            ["system"] = systemPrompt,
            ["messages"] = list,
        };
        if (toolArray.Count > 0) body["tools"] = toolArray;
        return body;
    }

    internal static AgentLlmResponse ParseAnthropic(string json)
    {
        var root = JsonNode.Parse(json) ?? throw new AgentLlmException("Empty response from the AI provider");
        var text = new StringBuilder();
        var calls = new List<AgentToolCall>();
        foreach (var block in root["content"] as JsonArray ?? new JsonArray())
        {
            var type = block?["type"]?.GetValue<string>();
            if (type == "text")
            {
                if (text.Length > 0) text.Append('\n');
                text.Append(block!["text"]?.GetValue<string>());
            }
            else if (type == "tool_use")
            {
                calls.Add(new AgentToolCall(
                    block!["id"]?.GetValue<string>() ?? "toolu_" + Guid.NewGuid().ToString("N")[..12],
                    block["name"]?.GetValue<string>() ?? "",
                    block["input"]?.ToJsonString() ?? "{}"));
            }
        }
        var usage = root["usage"];
        return new AgentLlmResponse(text.Length == 0 ? null : text.ToString(), calls,
            usage?["input_tokens"]?.GetValue<int>() ?? 0,
            usage?["output_tokens"]?.GetValue<int>() ?? 0);
    }
}
