using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Application.Interfaces;

public interface IWebhookManager
{
    Task<Guid> RegisterAsync(WebhookRegistration webhook, CancellationToken ct = default);
    Task UnregisterAsync(Guid webhookId, CancellationToken ct = default);
    Task<List<WebhookRegistration>> ListWebhooksAsync(WebhookFilters? filters = null, CancellationToken ct = default);
    Task DispatchAsync(WebhookEvent webhookEvent, CancellationToken ct = default);
    Task<WebhookRegistration?> GetByIdAsync(Guid webhookId, CancellationToken ct = default);
    Task UpdateAsync(Guid webhookId, WebhookUpdateRequest request, CancellationToken ct = default);
    Task<PagedResult<WebhookDelivery>> GetDeliveriesAsync(Guid webhookId, int page, int pageSize, CancellationToken ct = default);
}
