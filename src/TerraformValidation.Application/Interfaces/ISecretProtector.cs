namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Envelope-encryption facade over an <see cref="IKmsProvider"/>. Protects secrets with a fresh
/// per-secret DEK (AES-256-GCM) whose DEK is wrapped by the KEK, and reverses the process to
/// recover plaintext. Rotation re-wraps the DEK under the current KEK version while leaving the
/// ciphertext unchanged (Requirements 12.1, 12.3, 12.4, 12.5, 13).
/// </summary>
public interface ISecretProtector
{
    /// <summary>
    /// Generates a fresh per-secret DEK, encrypts <paramref name="plaintext"/> with AES-256-GCM,
    /// and wraps the DEK via the configured KMS provider.
    /// </summary>
    Task<ProtectedSecret> ProtectAsync(string plaintext, CancellationToken ct);

    /// <summary>Reverses <see cref="ProtectAsync"/> to recover the original plaintext.</summary>
    Task<string> UnprotectAsync(ProtectedSecret secret, CancellationToken ct);

    /// <summary>
    /// Rotation: re-wraps the DEK under the current KEK version; the ciphertext and plaintext are
    /// unchanged (Requirement 13).
    /// </summary>
    Task<ProtectedSecret> RewrapAsync(ProtectedSecret secret, CancellationToken ct);
}
