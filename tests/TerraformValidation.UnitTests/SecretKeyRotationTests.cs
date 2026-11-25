using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Secrets;
using SecretsOptions = TerraformValidation.Application.Configuration.Secrets;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for key rotation (Requirements 13.1, 13.2, 13.3). Rotation is driven by advancing
/// <c>Secrets:KekVersion</c>: writes wrap under the current version, reads unwrap under the version
/// recorded on the row, and <c>RewrapAsync</c> moves a DEK to the current version without touching
/// the secret payload. <see cref="LocalDevKmsProvider"/> derives a distinct KEK per version from
/// deterministic local material, so a provider configured at version N+1 can still unwrap DEKs
/// wrapped at version N — exactly the coexistence the requirements demand.
/// </summary>
public class SecretKeyRotationTests
{
    private const string KeyId = "rotation-test-kek";

    private static LocalDevKmsProvider ProviderAtVersion(int version) => new(
        new SecretsOptions { KekKeyId = KeyId, KekVersion = version },
        NullLogger<LocalDevKmsProvider>.Instance);

    private static SecretProtector ProtectorAtVersion(int version) => new(
        ProviderAtVersion(version),
        NullLogger<SecretProtector>.Instance);

    [Fact]
    public async Task Wrap_UsesCurrentKekVersion()
    {
        // Requirement 13.3: a secret written after rotation records the current KEK version.
        var atV3 = ProtectorAtVersion(3);

        var secret = await atV3.ProtectAsync("written-after-rotation", CancellationToken.None);

        Assert.Equal(3, secret.WrappedDek.KekVersion);
        Assert.Equal(KeyId, secret.WrappedDek.KekKeyId);
    }

    [Fact]
    public async Task Unprotect_AfterCurrentVersionAdvances_StillReadsSecretWrappedUnderOldVersion()
    {
        // Requirement 13.2: reads decrypt with the version recorded on the row, not the current one.
        var atV1 = ProtectorAtVersion(1);
        var secret = await atV1.ProtectAsync("written-before-rotation", CancellationToken.None);
        Assert.Equal(1, secret.WrappedDek.KekVersion);

        var atV2 = ProtectorAtVersion(2);
        var recovered = await atV2.UnprotectAsync(secret, CancellationToken.None);

        Assert.Equal("written-before-rotation", recovered);
    }

    [Fact]
    public async Task Rewrap_MovesDekToCurrentVersion_KeepingCiphertextIdenticalAndPlaintextRecoverable()
    {
        // Requirement 13.1: rotation re-wraps the DEK under the new version; the payload is untouched.
        var atV1 = ProtectorAtVersion(1);
        var original = await atV1.ProtectAsync("rotate-me", CancellationToken.None);

        var atV2 = ProtectorAtVersion(2);
        var rotated = await atV2.RewrapAsync(original, CancellationToken.None);

        Assert.Equal(2, rotated.WrappedDek.KekVersion);
        Assert.Equal(KeyId, rotated.WrappedDek.KekKeyId);
        // The wrapped DEK changed...
        Assert.NotEqual(original.WrappedDek.CipherBlob, rotated.WrappedDek.CipherBlob);
        // ...while the secret payload was neither decrypted nor rewritten.
        Assert.Same(original.Ciphertext, rotated.Ciphertext);
        Assert.Same(original.Nonce, rotated.Nonce);
        Assert.Same(original.AuthTag, rotated.AuthTag);
        Assert.Equal(original.Ciphertext, rotated.Ciphertext);
        // And the plaintext is still recoverable under the new version.
        Assert.Equal("rotate-me", await atV2.UnprotectAsync(rotated, CancellationToken.None));
    }

    [Fact]
    public async Task SecretsAtDifferentKekVersions_Coexist()
    {
        // Requirement 13.2: a mix of pre- and post-rotation rows all remain readable.
        var atV1 = ProtectorAtVersion(1);
        var atV2 = ProtectorAtVersion(2);

        var oldSecret = await atV1.ProtectAsync("old-version-secret", CancellationToken.None);
        var newSecret = await atV2.ProtectAsync("new-version-secret", CancellationToken.None);
        var rotatedSecret = await atV2.RewrapAsync(
            await atV1.ProtectAsync("rotated-secret", CancellationToken.None), CancellationToken.None);

        Assert.Equal(1, oldSecret.WrappedDek.KekVersion);
        Assert.Equal(2, newSecret.WrappedDek.KekVersion);
        Assert.Equal(2, rotatedSecret.WrappedDek.KekVersion);

        // The post-rotation process reads every row regardless of the version it was wrapped under.
        Assert.Equal("old-version-secret", await atV2.UnprotectAsync(oldSecret, CancellationToken.None));
        Assert.Equal("new-version-secret", await atV2.UnprotectAsync(newSecret, CancellationToken.None));
        Assert.Equal("rotated-secret", await atV2.UnprotectAsync(rotatedSecret, CancellationToken.None));
    }

    [Fact]
    public async Task Rewrap_WhenAlreadyAtCurrentVersion_LeavesTheRowUnchanged()
    {
        var atV2 = ProtectorAtVersion(2);
        var secret = await atV2.ProtectAsync("already-current", CancellationToken.None);

        var rotated = await atV2.RewrapAsync(secret, CancellationToken.None);

        Assert.Equal(2, rotated.WrappedDek.KekVersion);
        Assert.Equal(secret.WrappedDek.CipherBlob, rotated.WrappedDek.CipherBlob);
        Assert.Equal("already-current", await atV2.UnprotectAsync(rotated, CancellationToken.None));
    }

    [Fact]
    public async Task Unwrap_UsesRecordedVersion_SoRotatedProviderRecoversTheSameDek()
    {
        var dek = RandomNumberGenerator.GetBytes(32);
        var wrappedAtV1 = await ProviderAtVersion(1).WrapAsync(dek, CancellationToken.None);

        var recovered = await ProviderAtVersion(2).UnwrapAsync(wrappedAtV1, CancellationToken.None);

        Assert.Equal(1, wrappedAtV1.KekVersion);
        Assert.Equal(dek, recovered);
    }

    [Fact]
    public async Task Unwrap_WithMislabelledVersion_Fails_ProvingPerVersionKeySeparation()
    {
        var dek = RandomNumberGenerator.GetBytes(32);
        var provider = ProviderAtVersion(2);
        var wrappedAtV1 = await ProviderAtVersion(1).WrapAsync(dek, CancellationToken.None);

        // Each version has its own KEK, so a blob relabelled to another version cannot be unwrapped.
        var mislabelled = wrappedAtV1 with { KekVersion = 2 };

        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => provider.UnwrapAsync(mislabelled, CancellationToken.None));
    }

    [Fact]
    public async Task Unwrap_RejectsForeignKeyIdAndInvalidVersion()
    {
        var provider = ProviderAtVersion(1);
        var wrapped = await provider.WrapAsync(RandomNumberGenerator.GetBytes(32), CancellationToken.None);

        await Assert.ThrowsAsync<CryptographicException>(
            () => provider.UnwrapAsync(wrapped with { KekKeyId = "some-other-kek" }, CancellationToken.None));
        await Assert.ThrowsAsync<CryptographicException>(
            () => provider.UnwrapAsync(wrapped with { KekVersion = 0 }, CancellationToken.None));
    }
}
