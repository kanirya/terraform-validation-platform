using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence.Repositories;

public class AiApiKeyRepository : IAiApiKeyRepository
{
    private readonly PlatformDbContext _db;

    public AiApiKeyRepository(PlatformDbContext db) => _db = db;

    public async Task<AiApiKey?> GetOrgKeyAsync(Guid orgId, string providerId, CancellationToken ct = default)
    {
        return await _db.AiApiKeys
            .FirstOrDefaultAsync(k => k.OrganizationId == orgId && k.ProviderId == providerId && k.UserId == null, ct);
    }

    public async Task<AiApiKey?> GetUserKeyAsync(Guid userId, string providerId, CancellationToken ct = default)
    {
        return await _db.AiApiKeys
            .FirstOrDefaultAsync(k => k.UserId == userId && k.ProviderId == providerId, ct);
    }

    public async Task<List<AiApiKey>> GetAllForOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        return await _db.AiApiKeys
            .Where(k => k.OrganizationId == orgId)
            .ToListAsync(ct);
    }

    public async Task<AiApiKey> UpsertAsync(AiApiKey key, CancellationToken ct = default)
    {
        AiApiKey? existing;

        if (key.UserId is not null)
        {
            existing = await _db.AiApiKeys
                .FirstOrDefaultAsync(k => k.UserId == key.UserId && k.ProviderId == key.ProviderId, ct);
        }
        else
        {
            existing = await _db.AiApiKeys
                .FirstOrDefaultAsync(k => k.OrganizationId == key.OrganizationId && k.ProviderId == key.ProviderId && k.UserId == null, ct);
        }

        if (existing is not null)
        {
            existing.EncryptedKey = key.EncryptedKey;
            // Carry the envelope-encryption columns across too, otherwise an enveloped key written
            // over an existing row would lose its ciphertext and wrapped DEK (Requirement 12.5).
            ManagedSecretEnvelope.CopyTo(key, existing);
            existing.UpdatedAt = DateTime.UtcNow;
            _db.AiApiKeys.Update(existing);
        }
        else
        {
            key.CreatedAt = DateTime.UtcNow;
            key.UpdatedAt = DateTime.UtcNow;
            _db.AiApiKeys.Add(key);
            existing = key;
        }

        await _db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await _db.AiApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct);
        if (entity is not null)
        {
            _db.AiApiKeys.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }
}
