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

    // IPv4 and IPv6 private/loopback/link-local/metadata addresses are refused, for literal hosts and resolved names.
    private static Task<bool> IsUrlSafe(string url) =>
        TerraformValidation.Infrastructure.Services.OutboundUrlGuard.IsSafeAsync(url);

    private record WebhookQueueItem(
        Guid DeliveryId,
        string WebhookUrl,
        string Payload,
        string? Signature,
        string EventType,
        Guid WebhookId
    );
}
