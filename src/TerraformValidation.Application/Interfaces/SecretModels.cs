namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// A data-encryption key (DEK) that has been wrapped (encrypted) by a key-encryption key (KEK)
/// held in an <c>IKmsProvider</c>. Only the wrapped form is ever persisted; the plaintext DEK
/// exists transiently in memory during protect/unprotect. <see cref="KekVersion"/> records the
/// KEK version used so multiple versions coexist safely across key rotation (Requirement 13.2).
/// </summary>
public sealed record WrappedDek(byte[] CipherBlob, string KekKeyId, int KekVersion);

/// <summary>
/// A secret protected via envelope encryption: the plaintext is encrypted with AES-256-GCM using
/// a fresh per-secret DEK, and the DEK is wrapped by the KEK. Only the ciphertext, nonce, auth tag
/// and <see cref="WrappedDek"/> are persisted; there is no static application-wide key
/// (Requirements 12.1, 12.3, 12.4, 12.5).
/// </summary>
public sealed record ProtectedSecret(
    byte[] Ciphertext,
    byte[] Nonce,
    byte[] AuthTag,
    WrappedDek WrappedDek);
