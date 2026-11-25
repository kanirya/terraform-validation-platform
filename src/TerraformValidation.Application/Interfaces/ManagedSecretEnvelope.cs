using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Maps between the envelope-encryption columns on an <see cref="IEnvelopeProtectedSecret"/> and the
/// <see cref="ProtectedSecret"/> shape consumed by <see cref="ISecretProtector"/>. Kept separate
/// from the entities so the Domain layer stays free of crypto types, and shared by the secret
/// read/use sites so they all agree on the on-row representation (Requirements 12.5, 14.2).
/// </summary>
public static class ManagedSecretEnvelope
{
    /// <summary>
    /// Written to a legacy secret column that is non-nullable in the schema once the secret has
    /// been moved into the envelope columns. It is a marker, not a secret: reads of a migrated row
    /// never consult the legacy column, so no copy of the plaintext remains under the legacy
    /// static-key scheme (Requirement 12.3).
    /// </summary>
    public const string LegacyPlaceholder = "__enveloped__";

    /// <summary>True when every envelope column needed to decrypt the secret is populated.</summary>
    public static bool HasEnvelope(IEnvelopeProtectedSecret holder)
    {
        ArgumentNullException.ThrowIfNull(holder);
        return holder.SecretCiphertext is not null
            && holder.SecretNonce is not null
            && holder.SecretAuthTag is not null
            && holder.DekWrapped is not null
            && !string.IsNullOrEmpty(holder.KekKeyId)
            && holder.KekVersion.HasValue;
    }

    /// <summary>
    /// Projects the envelope columns onto a <see cref="ProtectedSecret"/> for
    /// <see cref="ISecretProtector.UnprotectAsync"/>.
    /// </summary>
    public static ProtectedSecret ToProtectedSecret(IEnvelopeProtectedSecret holder)
    {
        ArgumentNullException.ThrowIfNull(holder);
        if (!HasEnvelope(holder))
            throw new InvalidOperationException("The entity does not carry a complete envelope-encrypted secret.");

        return new ProtectedSecret(
            holder.SecretCiphertext!,
            holder.SecretNonce!,
            holder.SecretAuthTag!,
            new WrappedDek(holder.DekWrapped!, holder.KekKeyId!, holder.KekVersion!.Value));
    }

    /// <summary>
    /// Writes a <see cref="ProtectedSecret"/> onto the envelope columns and marks the row migrated.
    /// </summary>
    public static void Apply(IEnvelopeProtectedSecret holder, ProtectedSecret secret)
    {
        ArgumentNullException.ThrowIfNull(holder);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(secret.WrappedDek);

        holder.SecretCiphertext = secret.Ciphertext;
        holder.SecretNonce = secret.Nonce;
        holder.SecretAuthTag = secret.AuthTag;
        holder.DekWrapped = secret.WrappedDek.CipherBlob;
        holder.KekKeyId = secret.WrappedDek.KekKeyId;
        holder.KekVersion = secret.WrappedDek.KekVersion;
        holder.SecretMigrated = true;
    }

    /// <summary>Clears the envelope columns and marks the row as not migrated.</summary>
    public static void Clear(IEnvelopeProtectedSecret holder)
    {
        ArgumentNullException.ThrowIfNull(holder);

        holder.SecretCiphertext = null;
        holder.SecretNonce = null;
        holder.SecretAuthTag = null;
        holder.DekWrapped = null;
        holder.KekKeyId = null;
        holder.KekVersion = null;
        holder.SecretMigrated = false;
    }

    /// <summary>
    /// Copies the envelope columns (and the migrated flag) from one holder onto another. Used by
    /// repository upserts, which project a detached instance onto the tracked row field by field.
    /// </summary>
    public static void CopyTo(IEnvelopeProtectedSecret source, IEnvelopeProtectedSecret target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        target.SecretCiphertext = source.SecretCiphertext;
        target.SecretNonce = source.SecretNonce;
        target.SecretAuthTag = source.SecretAuthTag;
        target.DekWrapped = source.DekWrapped;
        target.KekKeyId = source.KekKeyId;
        target.KekVersion = source.KekVersion;
        target.SecretMigrated = source.SecretMigrated;
    }
}
