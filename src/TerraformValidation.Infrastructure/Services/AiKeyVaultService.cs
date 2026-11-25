using Microsoft.Extensions.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Secrets;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Resolves and stores AI provider API keys. Every read and write goes through
/// <see cref="IManagedSecretAccessor"/>, so a key whose row has been converted to envelope
/// encryption is decrypted by unwrapping its data-encryption key (Requirement 12.4) while a row the
/// migration has not reached yet is still read from the legacy <see cref="AiApiKey.EncryptedKey"/>
/// column (Requirement 14.2). With no KMS provider configured the accessor has no protector and both
/// paths stay on the legacy cipher, unchanged.
/// </summary>
public class AiKeyVaultService : IAiKeyVault
{
    private readonly IAiApiKeyRepository _repo;
    private readonly IEnumerable<IModelProvider> _providers;
    private readonly IManagedSecretAccessor _secrets;
    private readonly LegacySecretCipher _legacyCipher;

    public AiKeyVaultService(
        IAiApiKeyRepository repo,
        IEnumerable<IModelProvider> providers,
        IConfiguration config,
        IManagedSecretAccessor? secrets = null)
    {
        _repo = repo;
        _providers = providers;
        _secrets = secrets ?? ManagedSecretAccessor.LegacyOnly;
        _legacyCipher = new LegacySecretCipher(config);
    }

    public async Task<string?> ResolveKeyAsync(Guid userId, Guid orgId, string providerId, CancellationToken ct = default)
    {
        // User key takes priority
        var userKey = await _repo.GetUserKeyAsync(userId, providerId, ct);
        if (userKey is not null) return await ReadKeyAsync(userKey, ct);

        // Fall back to org key
        if (orgId != Guid.Empty)
        {
            var orgKey = await _repo.GetOrgKeyAsync(orgId, providerId, ct);
            if (orgKey is not null) return await ReadKeyAsync(orgKey, ct);
        }

        return null;
    }

    public async Task StoreKeyAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default)
    {
        var entity = new AiApiKey
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            UserId = userId,
            ProviderId = providerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // New keys are enveloped whenever a protector is available (Requirements 12.1, 12.5). The
        // legacy column is non-nullable in the schema, so it carries a non-secret marker instead of
        // a second copy of the key under the static application-wide key (Requirement 12.3).
        var enveloped = await _secrets.WriteAsync(entity, apiKey, ct);
        entity.EncryptedKey = enveloped
            ? ManagedSecretEnvelope.LegacyPlaceholder
            : _legacyCipher.Encrypt(apiKey);

        await _repo.UpsertAsync(entity, ct);
    }

    public async Task<bool> ValidateAndStoreAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default)
    {
        var provider = _providers.FirstOrDefault(p => p.ProviderId == providerId);
        if (provider is null) return false;

        var isValid = await provider.ValidateKeyAsync(apiKey, ct);
        if (!isValid) return false;

        await StoreKeyAsync(orgId, userId, providerId, apiKey, ct);
        return true;
    }

    private Task<string?> ReadKeyAsync(AiApiKey key, CancellationToken ct)
        => _secrets.ReadAsync(key, key.EncryptedKey, _legacyCipher.Decrypt, ct);
}
