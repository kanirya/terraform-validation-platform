using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class WebhookRepository : IWebhookRepository
{
    private readonly PlatformDbContext _db;

    public WebhookRepository(PlatformDbContext db) => _db = db;

    public async Task<WebhookRegistration> AddAsync(WebhookRegistration webhook, CancellationToken ct = default)
    {
        _db.Webhooks.Add(webhook);
        await _db.SaveChangesAsync(ct);
        return webhook;
    }

    public async Task<WebhookRegistration?> FindByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.Webhooks.FirstOrDefaultAsync(w => w.Id == id, ct);
    }

    public async Task<List<WebhookRegistration>> ListAsync(WebhookFilters? filters = null, CancellationToken ct = default)
    {
        var query = _db.Webhooks.AsQueryable();

        if (filters?.Environment is not null)
            query = query.Where(w => w.Environment == filters.Environment);

        if (filters?.Active is not null)
            query = query.Where(w => w.Active == filters.Active);

        return await query.OrderByDescending(w => w.CreatedAt).ToListAsync(ct);
    }

    public async Task RemoveAsync(Guid id, CancellationToken ct = default)
    {
        var webhook = await _db.Webhooks.FirstOrDefaultAsync(w => w.Id == id, ct)
            ?? throw new NotFoundException(nameof(WebhookRegistration), id);

        _db.Webhooks.Remove(webhook);
        await _db.SaveChangesAsync(ct);
    }
}
