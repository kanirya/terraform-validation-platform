using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Secrets;

/// <summary>
/// A development-only <see cref="IKmsProvider"/> that emulates envelope encryption without an
/// external key service. It holds a locally-derived key-encryption key (KEK) and wraps/unwraps the
/// per-secret DEK with AES-256-GCM, exercising the full wrap/unwrap/rewrap path (Requirement 12.2).
/// A distinct KEK is derived per version so that multiple versions coexist across key rotation
/// (Requirement 13.2). This provider is NOT suitable for production: the KEK is derived from local
/// configuration rather than protected by a hardware/managed key service.
/// </summary>
public sealed class LocalDevKmsProvider : IKmsProvider
{
    private const int NonceSize = 12;   // AES-GCM standard nonce length
    private const int TagSize = 16;     // AES-GCM standard authentication tag length
    private const int KeySize = 32;     // AES-256

    private readonly string _keyId;
    private readonly int _currentVersion;
    private readonly byte[] _baseMaterial;
    private readonly ILogger<LocalDevKmsProvider> _logger;

    public LocalDevKmsProvider(Application.Configuration.Secrets options, ILogger<LocalDevKmsProvider> logger)
    {
        _logger = logger;
        _keyId = string.IsNullOrWhiteSpace(options.KekKeyId) ? "local-dev-kek" : options.KekKeyId!;
        // Rotation is driven by configuration: advancing Secrets:KekVersion makes new writes use the
        // new version while older versions remain derivable for reads (Requirements 13.2, 13.3).
        _currentVersion = options.KekVersion > 0 ? options.KekVersion : 1;
        // Base material seeds the per-version KEK derivation. In development this is deterministic
        // from the configured key id so wrap/unwrap survives process restarts; production must use
        // aws-kms or azure-kv instead.
        _baseMaterial = Encoding.UTF8.GetBytes($"local-dev-kms::{_keyId}");
    }

    public string ProviderId => "local-dev";

    public string CurrentKeyId => $"{_keyId}:v{_currentVersion}";

    public Task<WrappedDek> WrapAsync(byte[] plaintextDek, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plaintextDek);
        var wrapped = WrapWithVersion(plaintextDek, _currentVersion);
        return Task.FromResult(wrapped);
    }

    public Task<byte[]> UnwrapAsync(WrappedDek wrapped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(wrapped);
        var dek = UnwrapWithVersion(wrapped);
        return Task.FromResult(dek);
    }

    public Task<WrappedDek> RewrapAsync(WrappedDek wrapped, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(wrapped);

        // Already under the current KEK version: nothing to move (idempotent rotation pass).
        if (wrapped.KekVersion == _currentVersion && string.Equals(wrapped.KekKeyId, _keyId, StringComparison.Ordinal))
            return Task.FromResult(wrapped);

        // Unwrap with the version recorded on the row, then re-wrap under the current version.
        // The secret payload is never touched (Requirement 13.1).
        var dek = UnwrapWithVersion(wrapped);
        try
        {
            var rewrapped = WrapWithVersion(dek, _currentVersion);
            _logger.LogDebug(
                "Re-wrapped DEK from KEK version {OldVersion} to {NewVersion} under key {KeyId}.",
                wrapped.KekVersion, _currentVersion, _keyId);
            return Task.FromResult(rewrapped);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    private WrappedDek WrapWithVersion(byte[] plaintextDek, int version)
    {
        var kek = DeriveKek(version);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var ciphertext = new byte[plaintextDek.Length];
            var tag = new byte[TagSize];

            using var aes = new AesGcm(kek, TagSize);
            aes.Encrypt(nonce, plaintextDek, ciphertext, tag);

            // CipherBlob layout: nonce || tag || ciphertext.
            var blob = new byte[NonceSize + TagSize + ciphertext.Length];
            Buffer.BlockCopy(nonce, 0, blob, 0, NonceSize);
            Buffer.BlockCopy(tag, 0, blob, NonceSize, TagSize);
            Buffer.BlockCopy(ciphertext, 0, blob, NonceSize + TagSize, ciphertext.Length);

            return new WrappedDek(blob, _keyId, version);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    private byte[] UnwrapWithVersion(WrappedDek wrapped)
    {
        if (wrapped.CipherBlob is null || wrapped.CipherBlob.Length < NonceSize + TagSize)
            throw new CryptographicException("Wrapped DEK cipher blob is malformed.");
        if (wrapped.KekVersion <= 0)
            throw new CryptographicException($"Wrapped DEK records an invalid KEK version ({wrapped.KekVersion}).");
        if (!string.Equals(wrapped.KekKeyId, _keyId, StringComparison.Ordinal))
            throw new CryptographicException(
                $"Wrapped DEK was produced under KEK '{wrapped.KekKeyId}' which this provider does not hold.");

        // Derive the KEK for the version recorded on the row — not the current version — so secrets
        // written before a rotation stay readable and versions coexist (Requirement 13.2).
        var kek = DeriveKek(wrapped.KekVersion);
        try
        {
            var blob = wrapped.CipherBlob;
            var nonce = new byte[NonceSize];
            var tag = new byte[TagSize];
            var ciphertext = new byte[blob.Length - NonceSize - TagSize];
            Buffer.BlockCopy(blob, 0, nonce, 0, NonceSize);
            Buffer.BlockCopy(blob, NonceSize, tag, 0, TagSize);
            Buffer.BlockCopy(blob, NonceSize + TagSize, ciphertext, 0, ciphertext.Length);

            var plaintextDek = new byte[ciphertext.Length];
            using var aes = new AesGcm(kek, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintextDek);
            return plaintextDek;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    /// <summary>Derives a deterministic 256-bit KEK for a given version from the base material.</summary>
    private byte[] DeriveKek(int version)
    {
        // HKDF with the version as the info parameter yields a distinct key per KEK version.
        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ikm: _baseMaterial,
            outputLength: KeySize,
            salt: Encoding.UTF8.GetBytes(_keyId),
            info: Encoding.UTF8.GetBytes($"v{version}"));
    }
}
