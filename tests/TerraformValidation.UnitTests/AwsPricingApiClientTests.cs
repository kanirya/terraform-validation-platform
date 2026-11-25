using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

public class AwsPricingApiClientTests
{
    // ---- Live query against the AWS Pricing API (Requirement 16.1) ----

    [Fact]
    public async Task GetPricing_ParsesLowestOnDemandRateFromApiResponse()
    {
        // terms.OnDemand -> sku -> rate -> priceDimensions -> pricePerUnit.USD
        const string json = """
        {
          "terms": {
            "OnDemand": {
              "SKUA": {
                "SKUA.RATE": {
                  "priceDimensions": {
                    "SKUA.RATE.DIM": { "pricePerUnit": { "USD": "0.0464" } }
                  }
                }
              },
              "SKUB": {
                "SKUB.RATE": {
                  "priceDimensions": {
                    "SKUB.RATE.DIM": { "pricePerUnit": { "USD": "0.0116" } }
                  }
                }
              }
            }
          }
        }
        """;
        var client = new AwsPricingApiClient(FactoryReturning(HttpStatusCode.OK, json), NullLogger<AwsPricingApiClient>.Instance);

        var pricing = await client.GetPricingAsync("aws_instance", "us-east-1");

        Assert.NotNull(pricing);
        Assert.Equal(0.0116m, pricing!.HourlyPrice);          // lowest positive on-demand rate
        Assert.Equal(8.47m, pricing.MonthlyPrice);            // 0.0116 * 730, rounded to 2 dp
        Assert.Equal("aws_instance", pricing.ResourceType);
        Assert.Equal("us-east-1", pricing.Region);
    }

    // ---- Graceful handling when the API is unavailable (Requirement 16.6) ----

    [Fact]
    public async Task GetPricing_FallsBackToBaseline_WhenApiThrows()
    {
        var client = new AwsPricingApiClient(FactoryThrowing(), NullLogger<AwsPricingApiClient>.Instance);

        var pricing = await client.GetPricingAsync("aws_instance", "us-east-1");

        // No exception surfaces; a baseline estimate is returned instead.
        Assert.NotNull(pricing);
        Assert.Equal(30.00m, pricing!.MonthlyPrice);
    }

    [Fact]
    public async Task GetPricing_FallsBackToBaseline_WhenApiReturnsError()
    {
        var client = new AwsPricingApiClient(FactoryReturning(HttpStatusCode.ServiceUnavailable, ""), NullLogger<AwsPricingApiClient>.Instance);

        var pricing = await client.GetPricingAsync("aws_db_instance", "eu-west-1");

        Assert.NotNull(pricing);
        Assert.Equal(50.00m, pricing!.MonthlyPrice);
        Assert.Equal("eu-west-1", pricing.Region);
    }

    [Fact]
    public async Task GetPricing_ReturnsNull_ForUnknownResourceType()
    {
        var client = new AwsPricingApiClient(FactoryReturning(HttpStatusCode.OK, "{}"), NullLogger<AwsPricingApiClient>.Instance);

        var pricing = await client.GetPricingAsync("aws_unknown_thing", "us-east-1");

        Assert.Null(pricing);
    }

    [Fact]
    public async Task GetPricing_ReturnsNull_ForEmptyResourceType()
    {
        var client = new AwsPricingApiClient(FactoryThrowing(), NullLogger<AwsPricingApiClient>.Instance);

        Assert.Null(await client.GetPricingAsync("", "us-east-1"));
    }

    [Fact]
    public async Task GetPricing_HonorsCancellation()
    {
        var client = new AwsPricingApiClient(FactoryThrowing(), NullLogger<AwsPricingApiClient>.Instance);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetPricingAsync("aws_instance", "us-east-1", cts.Token));
    }

    // ---- Test doubles ----

    private static IHttpClientFactory FactoryReturning(HttpStatusCode status, string body)
        => new StubHttpClientFactory(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            })));

    private static IHttpClientFactory FactoryThrowing()
        => new StubHttpClientFactory(new StubHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            throw new HttpRequestException("simulated network failure");
        }));

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        public StubHttpClientFactory(HttpMessageHandler handler) => _handler = handler;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _responder(request, cancellationToken);
    }
}
