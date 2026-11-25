namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// A pluggable key-management provider that wraps and unwraps per-secret data-encryption keys
/// (DEKs) using a key-encryption key (KEK) it holds. Implementations include AWS KMS, Azure Key
/// Vault, and a local development provider. There is no single static application-wide key; each
/// secret's DEK is wrapped by the KEK (Requirements 12.2, 12.3, 13.1, 13.2, 13.3).
/// </summary>
public interface IKmsProvider
{
    /// <summary>Provider identifier: <c>"aws-kms"</c>, <c>"azure-kv"</c>, or <c>"local-dev"</c>.</summary>
    string ProviderId { get; }

    /// <summary>The current KEK identifier including version.</summary>
    string CurrentKeyId { get; }

    /// <summary>Wraps (encrypts) a plaintext DEK under the current KEK version.</summary>
    Task<WrappedDek> WrapAsync(byte[] plaintextDek, CancellationToken ct);

    /// <summary>Unwraps (decrypts) a previously wrapped DEK using the KEK version it records.</summary>
    Task<byte[]> UnwrapAsync(WrappedDek wrapped, CancellationToken ct);

    /// <summary>
    /// Re-wraps an existing DEK under the current KEK version without touching secret payloads
    /// (Requirement 13).
    /// </summary>
    Task<WrappedDek> RewrapAsync(WrappedDek wrapped, CancellationToken ct);
}
