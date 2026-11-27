using System.Net.Http.Json;
using System.Text.Json;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services.ModelProviders;

public class GeminiModelProvider : IModelProvider
{
    private readonly IHttpClientFactory _http;
    public string ProviderId => "gemini";
    public string DisplayName => "Google Gemini";
    public int MaxOutputTokens => 4096;

    public GeminiModelProvider(IHttpClientFactory http) => _http = http;

    public async Task<ModelChatResponse> SendAsync(ModelChatRequest request, string apiKey, CancellationToken ct = default)
    {
        var client = _http.CreateClient();
        var contents = request.Messages.Select(m => new
        {
            role = m.Role == "assistant" ? "model" : "user",
            parts = new[] { new { text = m.Content } }
        });

        var body = new { contents, generationConfig = new { maxOutputTokens = request.MaxTokens } };
        var url = $"https://generativelanguage.googleapis.com/v1/models/gemini-pro:generateContent?key={apiKey}";

        var resp = await client.PostAsJsonAsync(url, body, ct);
        var json = await resp.Content.ReadFromJsonAsync<JsonElement>(ct);

        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini API error: {resp.StatusCode}");

        var content = json.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
        return new ModelChatResponse(content, ProviderId, 0);
    }

    public async Task<bool> ValidateKeyAsync(string apiKey, CancellationToken ct = default)
    {
        try
        {
            // The key goes in a header so it never ends up in a URL (and in request logs).
            var client = _http.CreateClient();
            using var httpReq = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1/models");
            httpReq.Headers.Add("x-goog-api-key", apiKey);
            using var resp = await client.SendAsync(httpReq, ct);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }
}
