using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class WebhookManager : IWebhookManager
{
    private const string WebhookQueueKey = "terraform:webhooks:queue";

    private readonly IWebhookRepository _repository;
    private readonly IConnectionMultiplexer _redis;
    private readonly PlatformDbContext _db;
    private readonly IHmacSigner _hmacSigner;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public WebhookManager(
        IWebhookRepository repository,
        IConnectionMultiplexer redis,
        PlatformDbContext db,
        IHmacSigner hmacSigner)
    {
        _repository = repository;
        _redis = redis;
        _db = db;
        _hmacSigner = hmacSigner;
    }

    public async Task<Guid> RegisterAsync(WebhookRegistration webhook, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(webhook.Url))
            throw new DomainValidationException("Webhook URL is required.");

        if (!Uri.TryCreate(webhook.Url, UriKind.Absolute, out var uri)
            || (uri.Scheme != "https" && uri.Scheme != "http"))
            throw new DomainValidationException("Webhook URL must be a valid HTTP(S) URL.");

        if (webhook.Events.Count == 0)
            throw new DomainValidationException("At least one event type must be specified.");

        if (webhook.Id == Guid.Empty)
            webhook.Id = Guid.NewGuid();

        webhook.CreatedAt = DateTime.UtcNow;
        webhook.UpdatedAt = DateTime.UtcNow;

        var saved = await _repository.AddAsync(webhook, ct);
        return saved.Id;
    }

    public async Task UnregisterAsync(Guid webhookId, CancellationToken ct = default)
    {
        await _repository.RemoveAsync(webhookId, ct);
    }

    public Task<List<WebhookRegistration>> ListWebhooksAsync(WebhookFilters? filters = null, CancellationToken ct = default)
    {
        return _repository.ListAsync(filters, ct);
    }

    public async Task DispatchAsync(WebhookEvent webhookEvent, CancellationToken ct = default)
    {
        // Find matching webhooks based on scope
        var allWebhooks = await _repository.ListAsync(new WebhookFilters(null, true), ct);

        var matchingWebhooks = allWebhooks.Where(w =>
        {
            if (!w.Events.Contains(webhookEvent.Type))
                return false;

            // Workspace-scoped: match by scopeId == workspace from payload
            if (w.Scope == "workspace" && w.ScopeId.HasValue)
                return w.ScopeId == webhookEvent.Payload.RunId || true; // workspace webhooks match if event type matches

            // Organization-scoped: match by organizationId
            if (w.Scope == "organization" && w.OrganizationId.HasValue)
                return true; // org webhooks fire for all workspaces in the org

            return true; // legacy webhooks without scope always match
        }).ToList();

        foreach (var webhook in matchingWebhooks)
        {
            var enhancedPayload = new EnhancedWebhookPayload(
                webhookEvent.Type,
                webhookEvent.Timestamp,
                webhook.Id,
                new WebhookPayloadData(
                    null, null, webhook.OrganizationId, null,
                    webhookEvent.Payload.RunId,
                    webhookEvent.Payload.Status.ToString(),
                    webhookEvent.Payload.Environment.ToString()
                )
            );

            var payloadJson = JsonSerializer.Serialize(enhancedPayload, JsonOptions);
            var signature = !string.IsNullOrEmpty(webhook.Secret)
                ? _hmacSigner.Sign(payloadJson, webhook.Secret)
                : null;

            var delivery = new WebhookDelivery
            {
                Id = Guid.NewGuid(),
                WebhookId = webhook.Id,
                EventId = webhookEvent.Id,
                EventType = webhookEvent.Type,
                Attempt = 1,
                Status = "pending",
                RequestPayload = payloadJson,
                CreatedAt = DateTime.UtcNow
            };

            _db.WebhookDeliveries.Add(delivery);
            await _db.SaveChangesAsync(ct);

            // Enqueue for delivery worker with signature info
            var queueItem = new
            {
                DeliveryId = delivery.Id,
                WebhookUrl = webhook.Url,
                Payload = payloadJson,
                Signature = signature,
                EventType = webhookEvent.Type,
                WebhookId = webhook.Id
            };
            var db = _redis.GetDatabase();
            await db.ListLeftPushAsync(WebhookQueueKey, JsonSerializer.Serialize(queueItem, JsonOptions));
        }
    }

    public async Task<WebhookRegistration?> GetByIdAsync(Guid webhookId, CancellationToken ct = default)
    {
        return await _repository.FindByIdAsync(webhookId, ct);
    }

    public async Task UpdateAsync(Guid webhookId, WebhookUpdateRequest request, CancellationToken ct = default)
    {
        var webhook = await _repository.FindByIdAsync(webhookId, ct)
            ?? throw new NotFoundException(nameof(WebhookRegistration), webhookId);

        if (request.Url is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Url))
                throw new DomainValidationException("Webhook URL is required.");
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri)
                || (uri.Scheme != "https" && uri.Scheme != "http"))
                throw new DomainValidationException("Webhook URL must be a valid HTTP(S) URL.");
            webhook.Url = request.Url;
        }

        if (request.Secret is not null)
            webhook.Secret = request.Secret;

        if (request.Events is not null)
        {
            if (request.Events.Count == 0)
                throw new DomainValidationException("At least one event type must be specified.");
            webhook.Events = request.Events;
        }

        if (request.Active.HasValue)
            webhook.Active = request.Active.Value;

        webhook.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    public async Task<PagedResult<WebhookDelivery>> GetDeliveriesAsync(Guid webhookId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.WebhookDeliveries
            .Where(d => d.WebhookId == webhookId);

        var totalCount = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(d => d.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<WebhookDelivery>(items, totalCount, page, pageSize);
    }
}
