using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Workers;

public class WebhookDeliveryWorker : BackgroundService
{
    private const string WebhookQueueKey = "terraform:webhooks:queue";
    private static readonly int[] RetryDelaysMs = [1000, 5000, 30000]; // 1s, 5s, 30s

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WebhookDeliveryWorker> _logger;
    private readonly IConnectionMultiplexer _redis;
    private readonly IHttpClientFactory _httpClientFactory;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public WebhookDeliveryWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<WebhookDeliveryWorker> logger,
        IConnectionMultiplexer redis,
        IHttpClientFactory httpClientFactory)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _redis = redis;
        _httpClientFactory = httpClientFactory;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("WebhookDeliveryWorker starting");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var db = _redis.GetDatabase();
                var item = await db.ListRightPopAsync(WebhookQueueKey);

                if (item.IsNullOrEmpty)
                {
                    await Task.Delay(1000, stoppingToken);
                    continue;
                }

                var queueItem = JsonSerializer.Deserialize<WebhookQueueItem>((string)item!, JsonOptions);
                if (queueItem is null) continue;

                await DeliverWithRetryAsync(queueItem, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WebhookDeliveryWorker encountered an error");
                await Task.Delay(5000, stoppingToken);
            }
        }

        _logger.LogInformation("WebhookDeliveryWorker stopping");
    }

    private async Task DeliverWithRetryAsync(WebhookQueueItem item, CancellationToken ct)
    {
        if (!await IsUrlSafe(item.WebhookUrl))
        {
            _logger.LogWarning("Webhook URL {Url} blocked: targets private/reserved address", item.WebhookUrl);
            await UpdateDeliveryStatusAsync(item.DeliveryId, 1, "failed", null, "URL blocked: targets private/reserved address", ct);
            return;
        }

        var maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                var client = _httpClientFactory.CreateClient();
                var request = new HttpRequestMessage(HttpMethod.Post, item.WebhookUrl)
                {
                    Content = new StringContent(item.Payload, System.Text.Encoding.UTF8, "application/json")
                };

                request.Headers.Add("X-Webhook-Event", item.EventType);
                request.Headers.Add("X-Webhook-Delivery", item.DeliveryId.ToString());
                if (!string.IsNullOrEmpty(item.Signature))
                    request.Headers.Add("X-Signature-256", item.Signature);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(30));

                var response = await client.SendAsync(request, cts.Token);
                var statusCode = (int)response.StatusCode;

                await UpdateDeliveryStatusAsync(item.DeliveryId, attempt,
                    statusCode >= 200 && statusCode < 300 ? "delivered" : "pending",
                    statusCode, null, ct);

                if (statusCode >= 200 && statusCode < 300)
                {
                    _logger.LogInformation("Webhook delivered successfully: {DeliveryId}", item.DeliveryId);
                    return;
                }

                if (attempt < maxAttempts)
                {
                    var delay = RetryDelaysMs[attempt - 1];
                    _logger.LogWarning("Webhook delivery failed (attempt {Attempt}/{Max}, HTTP {Status}), retrying in {Delay}ms",
                        attempt, maxAttempts, statusCode, delay);
                    await Task.Delay(delay, ct);
                }
                else
                {
                    await UpdateDeliveryStatusAsync(item.DeliveryId, attempt, "failed", statusCode, $"HTTP {statusCode} after {maxAttempts} attempts", ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Webhook delivery error (attempt {Attempt}/{Max})", attempt, maxAttempts);

                if (attempt < maxAttempts)
                {
                    var delay = RetryDelaysMs[attempt - 1];
                    await Task.Delay(delay, ct);
                }
                else
                {
                    await UpdateDeliveryStatusAsync(item.DeliveryId, attempt, "failed", null, ex.Message, ct);
                }
            }
        }
    }

    private async Task UpdateDeliveryStatusAsync(Guid deliveryId, int attempt, string status, int? httpStatus, string? error, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var delivery = await db.WebhookDeliveries.FirstOrDefaultAsync(d => d.Id == deliveryId, ct);
            if (delivery is not null)
            {
                delivery.Attempt = attempt;
                delivery.Status = status;
                delivery.HttpStatus = httpStatus;
                delivery.Error = error;
                await db.SaveChangesAsync(ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update delivery status for {DeliveryId}", deliveryId);
        }
    }

    private static async Task<bool> IsUrlSafe(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != "https" && uri.Scheme != "http") return false;
        if (uri.IsLoopback) return false;
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return false;

        // Block private/reserved IP ranges
        if (System.Net.IPAddress.TryParse(uri.Host, out var ip))
        {
            var bytes = ip.GetAddressBytes();
            if (bytes[0] == 10) return false; // 10.0.0.0/8
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false; // 172.16.0.0/12
            if (bytes[0] == 192 && bytes[1] == 168) return false; // 192.168.0.0/16
            if (bytes[0] == 169 && bytes[1] == 254) return false; // 169.254.0.0/16 (link-local/IMDS)
            if (bytes[0] == 127) return false; // 127.0.0.0/8
            if (bytes[0] == 0) return false; // 0.0.0.0/8
        }

        // Also resolve hostname and check resolved IPs
        try
        {
            var addresses = await System.Net.Dns.GetHostAddressesAsync(uri.Host);
            foreach (var addr in addresses)
            {
                var b = addr.GetAddressBytes();
                if (b.Length < 4) continue;
                if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                    (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) ||
                    b[0] == 127 || b[0] == 0)
                    return false;
            }
        }
        catch { return false; } // DNS resolution failure = unsafe

        return true;
    }

    private record WebhookQueueItem(
        Guid DeliveryId,
        string WebhookUrl,
        string Payload,
        string? Signature,
        string EventType,
        Guid WebhookId
    );
}
