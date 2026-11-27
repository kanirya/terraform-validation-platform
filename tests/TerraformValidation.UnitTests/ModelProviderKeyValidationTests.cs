using System.Net;
using TerraformValidation.Infrastructure.Services.ModelProviders;

namespace TerraformValidation.UnitTests;

/// <summary>
/// How the Anthropic and Gemini providers check a key before it is saved: a read-only model list,
/// with the key in a header and never in the URL.
/// </summary>
public class ModelProviderKeyValidationTests
{
    private const string Key = "sk-validate-me-123";

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        public RecordingHandler(HttpStatusCode status) => _status = status;
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent("{}") });
        }
    }

    private sealed class Factory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public Factory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private static string Header(HttpRequestMessage request, string name) =>
        Assert.Single(request.Headers.GetValues(name));

    [Fact]
    public async Task Claude_ListsModels_WithKeyAndVersionHeaders()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK);

        Assert.True(await new ClaudeModelProvider(new Factory(handler)).ValidateKeyAsync(Key));

        var request = handler.Request!;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.anthropic.com/v1/models", request.RequestUri!.ToString());
        Assert.Equal(Key, Header(request, "x-api-key"));
        Assert.Equal("2023-06-01", Header(request, "anthropic-version"));
        Assert.DoesNotContain(Key, request.RequestUri.ToString());
    }

    [Fact]
    public async Task Gemini_ListsModels_WithKeyInHeaderNotUrl()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK);

        Assert.True(await new GeminiModelProvider(new Factory(handler)).ValidateKeyAsync(Key));

        var request = handler.Request!;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://generativelanguage.googleapis.com/v1/models", request.RequestUri!.ToString());
        Assert.Equal(Key, Header(request, "x-goog-api-key"));
        Assert.DoesNotContain(Key, request.RequestUri.ToString());
    }

    [Fact]
    public async Task RejectedKey_IsInvalid()
    {
        Assert.False(await new ClaudeModelProvider(new Factory(new RecordingHandler(HttpStatusCode.Unauthorized))).ValidateKeyAsync(Key));
        Assert.False(await new GeminiModelProvider(new Factory(new RecordingHandler(HttpStatusCode.Unauthorized))).ValidateKeyAsync(Key));
    }
}
