using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Secrets;

/// <summary>
/// Default <see cref="IManagedSecretAccessor"/>. The <see cref="ISecretProtector"/> dependency is
/// optional because envelope encryption is only wired in when a KMS provider is configured
/// (see <see cref="KmsProviderRegistration"/>); with no protector the accessor degrades to the
/// legacy read/write path so existing deployments behave exactly as before.
/// </summary>
public sealed class ManagedSecretAccessor : IManagedSecretAccessor
{
    private readonly ISecretProtector? _protector;
    private readonly ILogger<ManagedSecretAccessor> _logger;

    public ManagedSecretAccessor(ISecretProtector? protector, ILogger<ManagedSecretAccessor> logger)
    {
        _protector = protector;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// An accessor with no protector: every read and write uses the legacy path. Used as the default
    /// for call sites constructed without DI, and equivalent to running with no KMS provider configured.
    /// </summary>
    public static IManagedSecretAccessor LegacyOnly { get; } =
        new ManagedSecretAccessor(null, NullLogger<ManagedSecretAccessor>.Instance);

    /// <inheritdoc />
    public bool IsProtectionAvailable => _protector is not null;

    /// <inheritdoc />
    public async Task<string?> ReadAsync(
        IEnvelopeProtectedSecret holder,
        string? legacyValue,
        Func<string, string>? legacyDecrypt = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(holder);

        // Migrated rows are read exclusively by unwrapping the DEK and decrypting the ciphertext
        // (Requirement 12.4). The legacy column of a migrated row holds no usable secret.
        if (holder.SecretMigrated && ManagedSecretEnvelope.HasEnvelope(holder))
        {
            if (_protector is null)
                throw new InvalidOperationException(
                    "This secret has been migrated to envelope encryption but no KMS provider is configured. " +
                    "Set Secrets:KmsProvider to the provider that holds the key-encryption key.");

            return await _protector
                .UnprotectAsync(ManagedSecretEnvelope.ToProtectedSecret(holder), ct)
                .ConfigureAwait(false);
        }

        if (holder.SecretMigrated)
        {
            // Flag set without complete envelope columns: neither path can produce the secret, so
            // surface it rather than silently handing back the legacy placeholder.
            throw new InvalidOperationException(
                "This secret is marked as migrated but its envelope-encryption columns are incomplete.");
        }

        // Not yet migrated: keep serving the secret from its legacy column (Requirement 14.2).
        if (string.IsNullOrEmpty(legacyValue) || legacyValue == ManagedSecretEnvelope.LegacyPlaceholder)
            return null;

        return legacyDecrypt is null ? legacyValue : legacyDecrypt(legacyValue);
    }

    /// <inheritdoc />
    public async Task<bool> WriteAsync(IEnvelopeProtectedSecret holder, string? plaintext, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(holder);

        if (string.IsNullOrEmpty(plaintext) || _protector is null)
        {
            // Nothing to protect, or no provider configured: leave the envelope columns empty so the
            // row stays on the legacy path and remains readable without a KMS provider.
            ManagedSecretEnvelope.Clear(holder);
            return false;
        }

        var protectedSecret = await _protector.ProtectAsync(plaintext, ct).ConfigureAwait(false);
        ManagedSecretEnvelope.Apply(holder, protectedSecret);

        _logger.LogDebug(
            "Stored a managed secret enveloped under KEK {KekKeyId} v{KekVersion}.",
            holder.KekKeyId, holder.KekVersion);

        return true;
    }
}
