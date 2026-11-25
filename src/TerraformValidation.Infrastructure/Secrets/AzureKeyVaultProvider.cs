using Azure.Core;
using Azure.Identity;
using Azure.Security.KeyVault.Keys;
using Azure.Security.KeyVault.Keys.Cryptography;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Secrets;

/// <summary>
/// An <see cref="IKmsProvider"/> backed by Azure Key Vault. The per-secret DEK is wrapped/unwrapped
/// with Key Vault <c>WrapKey</c>/<c>UnwrapKey</c> under the configured KEK (Requirement 12.2). The
/// wrapped DEK records the fully-versioned Key Vault key identifier in <see cref="WrappedDek.KekKeyId"/>,
/// so unwrap always targets the exact key version used to wrap — allowing multiple versions to
/// coexist across rotation (Requirement 13.2).
/// </summary>
public sealed class AzureKeyVaultProvider : IKmsProvider
{
    // RSA-OAEP-256 is used to wrap the symmetric DEK under an RSA KEK held in Key Vault.
    private static readonly KeyWrapAlgorithm WrapAlgorithm = KeyWrapAlgorithm.RsaOaep256;

    private readonly string _vaultUri;
    private readonly string _keyName;
    private readonly int _currentVersion;
    private readonly TokenCredential _credential;
    private readonly ILogger<AzureKeyVaultProvider> _logger;

    // The resolved current key version is cached briefly so a rotation performed in Key Vault is
    // picked up by new writes without requiring a process restart (Requirement 13.3).
    private static readonly TimeSpan CurrentKeyCacheTtl = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile string? _currentKeyId;
    private DateTimeOffset _currentKeyIdExpiresAt = DateTimeOffset.MinValue;

    public AzureKeyVaultProvider(
        Application.Configuration.Secrets options,
        ILogger<AzureKeyVaultProvider> logger)
        : this(options, logger, new DefaultAzureCredential())
    {
    }

    public AzureKeyVaultProvider(
        Application.Configuration.Secrets options,
        ILogger<AzureKeyVaultProvider> logger,
        TokenCredential credential)
    {
        _logger = logger;
        _credential = credential;
        if (string.IsNullOrWhiteSpace(options.KeyVaultUri))
            throw new InvalidOperationException("Secrets:KeyVaultUri must be set when KmsProvider is 'azure-kv'.");
        if (string.IsNullOrWhiteSpace(options.KekKeyId))
            throw new InvalidOperationException("Secrets:KekKeyId must be set (Key Vault key name) when KmsProvider is 'azure-kv'.");
        _vaultUri = options.KeyVaultUri!;
        _keyName = options.KekKeyId!;
        // Platform-side rotation marker; the authoritative version is the Key Vault key version
        // recorded in WrappedDek.KekKeyId (Requirements 13.2, 13.3).
        _currentVersion = options.KekVersion > 0 ? options.KekVersion : 1;
    }

    public string ProviderId => "azure-kv";

    public string CurrentKeyId => _currentKeyId ?? $"{_vaultUri.TrimEnd('/')}/keys/{_keyName}";

    public async Task<WrappedDek> WrapAsync(byte[] plaintextDek, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plaintextDek);
        var keyId = await ResolveCurrentKeyIdAsync(ct);
        var crypto = new CryptographyClient(new Uri(keyId), _credential);
        var result = await crypto.WrapKeyAsync(WrapAlgorithm, plaintextDek, ct);
        return new WrappedDek(result.EncryptedKey, keyId, _currentVersion);
    }

    public async Task<byte[]> UnwrapAsync(WrappedDek wrapped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(wrapped);
        if (string.IsNullOrWhiteSpace(wrapped.KekKeyId))
            throw new InvalidOperationException("Wrapped DEK does not record the Key Vault key version it was wrapped under.");
        // Target the exact key version recorded on the row so rotated keys still decrypt
        // and multiple KEK versions coexist (Requirement 13.2).
        var crypto = new CryptographyClient(new Uri(wrapped.KekKeyId), _credential);
        var result = await crypto.UnwrapKeyAsync(WrapAlgorithm, wrapped.CipherBlob, ct);
        return result.Key;
    }

    public async Task<WrappedDek> RewrapAsync(WrappedDek wrapped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(wrapped);

        var currentKeyId = await ResolveCurrentKeyIdAsync(ct);
        // Already wrapped under the current key version: nothing to move.
        if (wrapped.KekVersion == _currentVersion && string.Equals(wrapped.KekKeyId, currentKeyId, StringComparison.Ordinal))
            return wrapped;

        // Unwrap with the recorded key version, then wrap under the current version. The secret
        // payload is never touched (Requirement 13.1).
        var dek = await UnwrapAsync(wrapped, ct);
        try
        {
            var rewrapped = await WrapAsync(dek, ct);
            _logger.LogDebug(
                "Re-wrapped DEK from Key Vault key {OldKeyId} v{OldVersion} to {NewKeyId} v{NewVersion}.",
                wrapped.KekKeyId, wrapped.KekVersion, rewrapped.KekKeyId, rewrapped.KekVersion);
            return rewrapped;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(dek);
        }
    }

    private async Task<string> ResolveCurrentKeyIdAsync(CancellationToken ct)
    {
        var cached = _currentKeyId;
        if (cached is not null && DateTimeOffset.UtcNow < _currentKeyIdExpiresAt) return cached;

        await _initLock.WaitAsync(ct);
        try
        {
            if (_currentKeyId is not null && DateTimeOffset.UtcNow < _currentKeyIdExpiresAt) return _currentKeyId;
            var keyClient = new KeyClient(new Uri(_vaultUri), _credential);
            KeyVaultKey key = await keyClient.GetKeyAsync(_keyName, cancellationToken: ct);
            _currentKeyId = key.Id.ToString();
            _currentKeyIdExpiresAt = DateTimeOffset.UtcNow.Add(CurrentKeyCacheTtl);
            return _currentKeyId;
        }
        finally
        {
            _initLock.Release();
        }
    }
}
