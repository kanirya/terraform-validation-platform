using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services.ModelProviders;

public class OpenAiModelProvider : IModelProvider
{
    private readonly IHttpClientFactory _http;
    public string ProviderId => "openai";
    public string DisplayName => "OpenAI GPT";
    public int MaxOutputTokens => 4096;

    public OpenAiModelProvider(IHttpClientFactory http) => _http = http;

    public async Task<ModelChatResponse> SendAsync(ModelChatRequest request, string apiKey, CancellationToken ct = default)
    {
        var client = _http.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        var body = new
        {
            model = "gpt-4o",
            max_tokens = request.MaxTokens,
            messages = request.Messages.Select(m => new { role = m.Role, content = m.Content })
        };

        var resp = await client.PostAsJsonAsync("https://api.openai.com/v1/chat/completions", body, ct);
        var json = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);

        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"OpenAI API error: {resp.StatusCode}");

        var content = json.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        var tokens = json.TryGetProperty("usage", out var usage) ? usage.GetProperty("completion_tokens").GetInt32() : 0;
        return new ModelChatResponse(content, ProviderId, tokens);
    }

    public async Task<bool> ValidateKeyAsync(string apiKey, CancellationToken ct = default)
    {
        try
        {
            var client = _http.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            var resp = await client.GetAsync("https://api.openai.com/v1/models", ct);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }
}
