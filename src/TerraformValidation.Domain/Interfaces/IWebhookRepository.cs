using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Domain.Interfaces;

public interface IWebhookRepository
{
    Task<WebhookRegistration> AddAsync(WebhookRegistration webhook, CancellationToken ct = default);
    Task<WebhookRegistration?> FindByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<WebhookRegistration>> ListAsync(WebhookFilters? filters = null, CancellationToken ct = default);
    Task RemoveAsync(Guid id, CancellationToken ct = default);
}
