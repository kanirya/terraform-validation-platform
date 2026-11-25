using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Single read/write door for every <c>Managed_Secret</c> stored on an
/// <see cref="IEnvelopeProtectedSecret"/>. It hides whether a given row has been migrated to
/// envelope encryption yet: migrated rows are decrypted through
/// <see cref="ISecretProtector.UnprotectAsync"/> (Requirement 12.4) while rows the migration has not
/// reached are still served from their legacy column (Requirement 14.2). When no KMS provider is
/// configured there is no <see cref="ISecretProtector"/> at all, and every read and write falls back
/// to the legacy path so the platform keeps working unchanged (graceful degradation).
/// </summary>
public interface IManagedSecretAccessor
{
    /// <summary>
    /// True when envelope encryption is wired in (a KMS provider is configured). When false, writes
    /// stay on the legacy path and migrated rows cannot be read.
    /// </summary>
    bool IsProtectionAvailable { get; }

    /// <summary>
    /// Returns the plaintext secret for <paramref name="holder"/>.
    /// </summary>
    /// <param name="holder">The entity carrying the secret.</param>
    /// <param name="legacyValue">
    /// The value of the entity's legacy secret column, used when the row has not been migrated.
    /// </param>
    /// <param name="legacyDecrypt">
    /// Optional decryption for the legacy column. Omit it when the legacy column stores plaintext.
    /// </param>
    /// <returns>The plaintext, or <c>null</c> when no secret is stored.</returns>
    Task<string?> ReadAsync(
        IEnvelopeProtectedSecret holder,
        string? legacyValue,
        Func<string, string>? legacyDecrypt = null,
        CancellationToken ct = default);

    /// <summary>
    /// Stores <paramref name="plaintext"/> on <paramref name="holder"/>, enveloped when a protector
    /// is available (Requirements 12.1, 12.5).
    /// </summary>
    /// <returns>
    /// <c>true</c> when the secret was written to the envelope columns (the caller should set the
    /// legacy column to <see cref="ManagedSecretEnvelope.LegacyPlaceholder"/> when its schema
    /// requires a value, or to <c>null</c> otherwise); <c>false</c> when the caller must keep
    /// writing the legacy column itself.
    /// </returns>
    Task<bool> WriteAsync(IEnvelopeProtectedSecret holder, string? plaintext, CancellationToken ct = default);
}
