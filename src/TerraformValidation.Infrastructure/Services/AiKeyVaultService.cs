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

    public async Task<string?> GetOrganizationKeyAsync(Guid orgId, string providerId, CancellationToken ct = default)
    {
        var row = await _repo.GetOrgKeyAsync(orgId, providerId, ct);
        return row is null ? null : await ReadKeyAsync(row, ct);
    }

    public async Task<string?> GetPersonalKeyAsync(Guid userId, string providerId, CancellationToken ct = default)
    {
        var row = await _repo.GetUserKeyAsync(userId, providerId, ct);
        return row is null ? null : await ReadKeyAsync(row, ct);
    }

    public async Task<IReadOnlyList<AiKeyStatus>> ListKeysAsync(Guid? orgId, Guid? userId, CancellationToken ct = default)
    {
        var result = new List<AiKeyStatus>();
        if (userId is null && orgId is null) return result;
        var scope = userId is not null ? "personal" : "organization";

        // Metadata only: the rows are never decrypted here.
        foreach (var providerId in _providers.Select(p => p.ProviderId))
        {
            var row = await FindRowAsync(orgId, userId, providerId, ct);
            if (row is not null) result.Add(new AiKeyStatus(row.ProviderId, scope, row.UpdatedAt));
        }
        return result;
    }

    public async Task<bool> DeleteKeyAsync(Guid? orgId, Guid? userId, string providerId, CancellationToken ct = default)
    {
        var row = await FindRowAsync(orgId, userId, providerId, ct);
        if (row is null) return false;
        await _repo.DeleteAsync(row.Id, ct);
        return true;
    }

    /// <summary>Same scope rule as <see cref="IAiApiKeyRepository.UpsertAsync"/>: a user id means personal, else the org.</summary>
    private Task<AiApiKey?> FindRowAsync(Guid? orgId, Guid? userId, string providerId, CancellationToken ct) =>
        userId is { } user ? _repo.GetUserKeyAsync(user, providerId, ct)
        : orgId is { } org ? _repo.GetOrgKeyAsync(org, providerId, ct)
        : Task.FromResult<AiApiKey?>(null);

    private Task<string?> ReadKeyAsync(AiApiKey key, CancellationToken ct)
        => _secrets.ReadAsync(key, key.EncryptedKey, _legacyCipher.Decrypt, ct);
}
