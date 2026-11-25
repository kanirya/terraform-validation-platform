using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Secrets;

/// <summary>
/// Envelope encryption over a pluggable <see cref="IKmsProvider"/>. Every call to
/// <see cref="ProtectAsync"/> generates a brand-new random 256-bit data-encryption key (DEK),
/// encrypts the plaintext with AES-256-GCM under that DEK, and wraps the DEK with the KEK held by
/// the KMS provider (Requirement 12.1). Only the ciphertext, nonce, authentication tag, wrapped DEK
/// and KEK key id/version are returned for persistence (Requirement 12.5) — the plaintext DEK is
/// zeroed as soon as the operation completes and is never stored. There is deliberately no static,
/// application-wide encryption key anywhere in this type (Requirement 12.3):
/// <see cref="UnprotectAsync"/> obtains the DEK only by unwrapping it through the provider
/// (Requirement 12.4).
/// </summary>
public sealed class SecretProtector : ISecretProtector
{
    private const int DekSize = 32;   // AES-256 data-encryption key
    private const int NonceSize = 12; // AES-GCM standard 96-bit nonce
    private const int TagSize = 16;   // AES-GCM standard 128-bit authentication tag

    private readonly IKmsProvider _kms;
    private readonly ILogger<SecretProtector> _logger;

    public SecretProtector(IKmsProvider kms, ILogger<SecretProtector> logger)
    {
        _kms = kms ?? throw new ArgumentNullException(nameof(kms));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<ProtectedSecret> ProtectAsync(string plaintext, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        // A fresh DEK per secret: no two protected secrets share key material, and there is no
        // long-lived key held by this class (Requirements 12.1, 12.3).
        var dek = RandomNumberGenerator.GetBytes(DekSize);
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
            var ciphertext = new byte[plaintextBytes.Length];
            var tag = new byte[TagSize];

            try
            {
                using var aes = new AesGcm(dek, TagSize);
                aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintextBytes);
            }

            // Wrapping happens through the provider so the DEK at rest is protected by the KEK.
            var wrapped = await _kms.WrapAsync(dek, ct).ConfigureAwait(false);

            _logger.LogDebug(
                "Protected secret with a fresh DEK wrapped by KEK {KekKeyId} v{KekVersion} via provider {ProviderId}.",
                wrapped.KekKeyId, wrapped.KekVersion, _kms.ProviderId);

            return new ProtectedSecret(ciphertext, nonce, tag, wrapped);
        }
        finally
        {
            // The plaintext DEK never outlives the operation.
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    /// <inheritdoc />
    public async Task<string> UnprotectAsync(ProtectedSecret secret, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ValidateShape(secret);

        // The DEK is recovered exclusively by unwrapping the stored wrapped DEK with the KEK
        // version recorded on the row (Requirements 12.4, 13.2).
        var dek = await _kms.UnwrapAsync(secret.WrappedDek, ct).ConfigureAwait(false);
        try
        {
            if (dek.Length != DekSize)
                throw new CryptographicException("Unwrapped data-encryption key has an unexpected length.");

            var plaintextBytes = new byte[secret.Ciphertext.Length];
            try
            {
                using var aes = new AesGcm(dek, TagSize);
                aes.Decrypt(secret.Nonce, secret.Ciphertext, secret.AuthTag, plaintextBytes);
                return Encoding.UTF8.GetString(plaintextBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintextBytes);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    /// <inheritdoc />
    public async Task<ProtectedSecret> RewrapAsync(ProtectedSecret secret, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(secret.WrappedDek);

        // Rotation only re-wraps the DEK under the current KEK version; the secret payload
        // (ciphertext, nonce, tag) is never decrypted or rewritten (Requirement 13.1).
        var rewrapped = await _kms.RewrapAsync(secret.WrappedDek, ct).ConfigureAwait(false);

        _logger.LogDebug(
            "Re-wrapped DEK from KEK {OldKeyId} v{OldVersion} to {NewKeyId} v{NewVersion}; ciphertext untouched.",
            secret.WrappedDek.KekKeyId, secret.WrappedDek.KekVersion, rewrapped.KekKeyId, rewrapped.KekVersion);

        return secret with { WrappedDek = rewrapped };
    }

    private static void ValidateShape(ProtectedSecret secret)
    {
        if (secret.WrappedDek is null)
            throw new CryptographicException("Protected secret is missing its wrapped data-encryption key.");
        if (secret.Ciphertext is null)
            throw new CryptographicException("Protected secret is missing its ciphertext.");
        if (secret.Nonce is null || secret.Nonce.Length != NonceSize)
            throw new CryptographicException("Protected secret nonce is malformed.");
        if (secret.AuthTag is null || secret.AuthTag.Length != TagSize)
            throw new CryptographicException("Protected secret authentication tag is malformed.");
    }
}
