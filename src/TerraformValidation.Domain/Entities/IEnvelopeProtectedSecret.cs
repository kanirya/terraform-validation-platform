namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Implemented by entities that carry a secret protected with envelope encryption. These columns
/// coexist with the entity's legacy secret column while the secret migration runs:
/// <see cref="SecretMigrated"/> is the authoritative discriminator — while it is <c>false</c> the
/// legacy column still holds the secret and remains readable (Requirement 14.2); once it is
/// <c>true</c> the envelope columns hold the secret and are read by unwrapping the data-encryption
/// key through the configured KMS provider (Requirements 12.4, 12.5).
/// </summary>
public interface IEnvelopeProtectedSecret
{
    /// <summary>AES-256-GCM ciphertext of the secret, encrypted under the per-secret DEK.</summary>
    byte[]? SecretCiphertext { get; set; }

    /// <summary>96-bit AES-GCM nonce used to produce <see cref="SecretCiphertext"/>.</summary>
    byte[]? SecretNonce { get; set; }

    /// <summary>128-bit AES-GCM authentication tag for <see cref="SecretCiphertext"/>.</summary>
    byte[]? SecretAuthTag { get; set; }

    /// <summary>The per-secret data-encryption key, wrapped by the key-encryption key.</summary>
    byte[]? DekWrapped { get; set; }

    /// <summary>Identifier of the KEK that wrapped <see cref="DekWrapped"/>.</summary>
    string? KekKeyId { get; set; }

    /// <summary>KEK version that wrapped <see cref="DekWrapped"/> (Requirement 13.2).</summary>
    int? KekVersion { get; set; }

    /// <summary>
    /// True once the secret has been converted to envelope encryption. While false, the entity's
    /// legacy secret column is authoritative.
    /// </summary>
    bool SecretMigrated { get; set; }
}
