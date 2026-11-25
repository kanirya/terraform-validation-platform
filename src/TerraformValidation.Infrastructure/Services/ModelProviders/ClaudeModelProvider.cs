using System.Net.Http.Json;
using System.Text.Json;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services.ModelProviders;

public class ClaudeModelProvider : IModelProvider
{
    private readonly IHttpClientFactory _http;
    public string ProviderId => "claude";
    public string DisplayName => "Anthropic Claude";
    public int MaxOutputTokens => 4096;

    public ClaudeModelProvider(IHttpClientFactory http) => _http = http;

    public async Task<ModelChatResponse> SendAsync(ModelChatRequest request, string apiKey, CancellationToken ct = default)
    {
        var client = _http.CreateClient();
        var body = new
        {
            model = "claude-sonnet-4-20250514",
            max_tokens = request.MaxTokens,
            messages = request.Messages.Select(m => new { role = m.Role, content = m.Content })
        };

        var httpReq = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
        httpReq.Headers.Add("x-api-key", apiKey);
        httpReq.Headers.Add("anthropic-version", "2023-06-01");
        httpReq.Content = JsonContent.Create(body);

        var resp = await client.SendAsync(httpReq, ct);
        var json = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);

        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Claude API error: {resp.StatusCode}");

        var content = json.GetProperty("content")[0].GetProperty("text").GetString() ?? "";
        var tokens = json.TryGetProperty("usage", out var usage) ? usage.GetProperty("output_tokens").GetInt32() : 0;
        return new ModelChatResponse(content, ProviderId, tokens);
    }

    public async Task<bool> ValidateKeyAsync(string apiKey, CancellationToken ct = default)
    {
        try
        {
            var client = _http.CreateClient();
            var body = new { model = "claude-sonnet-4-20250514", max_tokens = 1, messages = new[] { new { role = "user", content = "hi" } } };
            var httpReq = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            httpReq.Headers.Add("x-api-key", apiKey);
            httpReq.Headers.Add("anthropic-version", "2023-06-01");
            httpReq.Content = JsonContent.Create(body);
            var resp = await client.SendAsync(httpReq, ct);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }
}
