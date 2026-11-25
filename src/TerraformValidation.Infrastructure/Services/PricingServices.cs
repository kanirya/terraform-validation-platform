using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class AwsPricingApiClient : IAwsPricingApiClient
{
    private const string PricingHost = "https://pricing.us-east-1.amazonaws.com";
    private const int HoursPerMonth = 730;

    private readonly IHttpClientFactory _http;
    private readonly ILogger<AwsPricingApiClient> _logger;

    // Maps Terraform resource types to the AWS Price List offer service codes.
    private static readonly Dictionary<string, string> ServiceCodes = new()
    {
        ["aws_instance"] = "AmazonEC2",
        ["aws_db_instance"] = "AmazonRDS",
        ["aws_s3_bucket"] = "AmazonS3",
        ["aws_lambda_function"] = "AWSLambda",
        ["aws_ecs_service"] = "AmazonECS",
        ["aws_lb"] = "AWSELB",
        ["aws_nat_gateway"] = "AmazonVPC",
        ["aws_elasticache_cluster"] = "AmazonElastiCache",
    };

    // Baseline monthly estimates used as a graceful fallback when the AWS Pricing
    // API is unavailable or returns no usable on-demand rate for the resource type.
    private static readonly Dictionary<string, decimal> FallbackMonthlyPrices = new()
    {
        ["aws_instance"] = 30.00m,
        ["aws_db_instance"] = 50.00m,
        ["aws_s3_bucket"] = 5.00m,
        ["aws_lambda_function"] = 10.00m,
        ["aws_ecs_service"] = 40.00m,
        ["aws_lb"] = 25.00m,
        ["aws_nat_gateway"] = 45.00m,
        ["aws_elasticache_cluster"] = 35.00m,
    };

    public AwsPricingApiClient(IHttpClientFactory http, ILogger<AwsPricingApiClient> logger)
    {
        _http = http; _logger = logger;
    }

    public async Task<ResourcePricing?> GetPricingAsync(string resourceType, string region, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(resourceType))
            return null;

        region = string.IsNullOrWhiteSpace(region) ? "us-east-1" : region;

        // Attempt a live query against the AWS Pricing API. Any failure (network
        // error, timeout, unexpected payload) is handled gracefully by falling back
        // to a baseline estimate rather than surfacing the exception to the caller.
        if (ServiceCodes.TryGetValue(resourceType, out var serviceCode))
        {
            try
            {
                var live = await QueryPricingApiAsync(serviceCode, resourceType, region, ct);
                if (live is not null)
                    return live;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // Honor caller cancellation.
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AWS Pricing API unavailable for {Type} in {Region}; using fallback estimate", resourceType, region);
            }
        }

        if (FallbackMonthlyPrices.TryGetValue(resourceType, out var monthly))
            return new ResourcePricing(resourceType, region, monthly / HoursPerMonth, monthly, DateTime.UtcNow);

        _logger.LogDebug("No pricing data available for resource type: {Type}", resourceType);
        return null;
    }

    private async Task<ResourcePricing?> QueryPricingApiAsync(string serviceCode, string resourceType, string region, CancellationToken ct)
    {
        // AWS publishes region-scoped on-demand price list offer files at a well-known path.
        // e.g. /offers/v1.0/aws/AmazonEC2/current/us-east-1/index.json
        var url = $"{PricingHost}/offers/v1.0/aws/{serviceCode}/current/{region}/index.json";
        var client = _http.CreateClient("aws-pricing");

        using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("AWS Pricing API returned {Status} for {Url}", (int)resp.StatusCode, url);
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var hourly = ExtractRepresentativeHourlyPrice(doc.RootElement);
        if (hourly is null or <= 0m)
            return null;

        var monthly = Math.Round(hourly.Value * HoursPerMonth, 2, MidpointRounding.AwayFromZero);
        return new ResourcePricing(resourceType, region, hourly.Value, monthly, DateTime.UtcNow);
    }

    // Extracts a representative (lowest positive) on-demand hourly USD rate from an
    // AWS price list offer file. This is a simplified per-service base rate; a fully
    // detailed estimate would filter by the exact instance/usage type.
    private static decimal? ExtractRepresentativeHourlyPrice(JsonElement root)
    {
        if (!root.TryGetProperty("terms", out var terms) ||
            !terms.TryGetProperty("OnDemand", out var onDemand) ||
            onDemand.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        decimal? min = null;
        foreach (var sku in onDemand.EnumerateObject())
        {
            foreach (var rate in sku.Value.EnumerateObject())
            {
                if (!rate.Value.TryGetProperty("priceDimensions", out var dims))
                    continue;

                foreach (var dim in dims.EnumerateObject())
                {
                    if (!dim.Value.TryGetProperty("pricePerUnit", out var ppu) ||
                        !ppu.TryGetProperty("USD", out var usd) ||
                        usd.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    if (decimal.TryParse(usd.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var price) &&
                        price > 0m &&
                        (min is null || price < min))
                    {
                        min = price;
                    }
                }
            }
        }

        return min;
    }
}

public class PricingCacheService : IPricingCacheService
{
    private readonly IConnectionMultiplexer _redis;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    public PricingCacheService(IConnectionMultiplexer redis) => _redis = redis;

    public async Task<ResourcePricing?> GetCachedPricingAsync(string resourceType, string region, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var val = await db.StringGetAsync($"pricing:{resourceType}:{region}");
        if (val.IsNullOrEmpty) return null;
        return JsonSerializer.Deserialize<ResourcePricing>((string)val!);
    }

    public async Task SetPricingAsync(string resourceType, string region, ResourcePricing pricing, CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var json = JsonSerializer.Serialize(pricing);
        await db.StringSetAsync($"pricing:{resourceType}:{region}", json, CacheTtl);
    }

    public async Task<PricingCacheStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var db = _redis.GetDatabase();
        var server = _redis.GetServers().First();
        var keys = server.Keys(pattern: "pricing:*").ToList();
        return new PricingCacheStatus(DateTime.UtcNow, keys.Count, 50, new List<string>());
    }
}
