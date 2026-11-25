using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Secrets;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="ManagedSecretAccessor"/>, the single read/write door the AI provider
/// key, SSO client secret and export-destination credential sites go through. They cover both sides
/// of the migration window: migrated rows are read by unwrapping the data-encryption key
/// (Requirement 12.4) and rows the migration has not reached are still read from their legacy column
/// (Requirement 14.2), including when no KMS provider is configured at all.
/// </summary>
public class ManagedSecretAccessorTests
{
    private static ManagedSecretAccessor WithProtector() => new(
        new SecretProtector(
            new LocalDevKmsProvider(
                new TerraformValidation.Application.Configuration.Secrets { KekKeyId = "unit-test-kek" },
                NullLogger<LocalDevKmsProvider>.Instance),
            NullLogger<SecretProtector>.Instance),
        NullLogger<ManagedSecretAccessor>.Instance);

    private static ManagedSecretAccessor WithoutProtector() =>
        new(null, NullLogger<ManagedSecretAccessor>.Instance);

    [Fact]
    public async Task Read_UnmigratedRow_ReturnsLegacyPlaintextColumn()
    {
        // The SSO client secret and SIEM auth header are stored as-is by the legacy path.
        var config = new SsoConfiguration { OidcClientSecret = "legacy-client-secret" };

        var value = await WithProtector().ReadAsync(config, config.OidcClientSecret);

        Assert.Equal("legacy-client-secret", value);
    }

    [Fact]
    public async Task Read_UnmigratedRow_AppliesLegacyDecryptionWhenProvided()
    {
        var cipher = new LegacySecretCipher("unit-test-key-material");
        var key = new AiApiKey { EncryptedKey = cipher.Encrypt("sk-live-abc123") };

        var value = await WithProtector().ReadAsync(key, key.EncryptedKey, cipher.Decrypt);

        Assert.Equal("sk-live-abc123", value);
    }

    [Fact]
    public async Task Read_UnmigratedRow_WithNoSecretStored_ReturnsNull()
    {
        var dest = new ExportDestination { SiemAuthHeader = null };

        Assert.Null(await WithProtector().ReadAsync(dest, dest.SiemAuthHeader));
    }

    [Fact]
    public async Task Write_Then_Read_RoundTripsThroughEnvelopeColumns()
    {
        var accessor = WithProtector();
        var dest = new ExportDestination { SiemAuthHeader = "Bearer siem-token" };

        var enveloped = await accessor.WriteAsync(dest, dest.SiemAuthHeader);
        // The caller clears the nullable legacy column once the secret is enveloped, so the read
        // below can only succeed via the envelope path.
        dest.SiemAuthHeader = null;

        Assert.True(enveloped);
        Assert.True(dest.SecretMigrated);
        Assert.NotNull(dest.SecretCiphertext);
        Assert.NotNull(dest.DekWrapped);
        Assert.Equal("unit-test-kek", dest.KekKeyId);
        Assert.Equal("Bearer siem-token", await accessor.ReadAsync(dest, dest.SiemAuthHeader));
    }

    [Fact]
    public async Task Write_WithNoProtector_LeavesRowOnLegacyPath()
    {
        var accessor = WithoutProtector();
        var key = new AiApiKey();

        var enveloped = await accessor.WriteAsync(key, "sk-live-abc123");

        Assert.False(accessor.IsProtectionAvailable);
        Assert.False(enveloped);
        Assert.False(key.SecretMigrated);
        Assert.Null(key.SecretCiphertext);
    }

    [Fact]
    public async Task Read_UnmigratedRow_WithNoProtector_StillReturnsLegacyValue()
    {
        // Graceful degradation: with no KMS provider configured, existing rows keep working.
        var config = new SsoConfiguration { OidcClientSecret = "legacy-client-secret" };

        var value = await WithoutProtector().ReadAsync(config, config.OidcClientSecret);

        Assert.Equal("legacy-client-secret", value);
    }

    [Fact]
    public async Task Read_MigratedRow_WithNoProtector_Throws()
    {
        var key = new AiApiKey { EncryptedKey = ManagedSecretEnvelope.LegacyPlaceholder };
        await WithProtector().WriteAsync(key, "sk-live-abc123");

        // Removing the KMS provider from configuration leaves migrated rows unreadable; that must
        // surface rather than silently returning the legacy placeholder.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => WithoutProtector().ReadAsync(key, key.EncryptedKey));
    }

    [Fact]
    public async Task Write_EmptyPlaintext_ClearsEnvelopeColumns()
    {
        var accessor = WithProtector();
        var config = new SsoConfiguration();
        await accessor.WriteAsync(config, "to-be-removed");

        var enveloped = await accessor.WriteAsync(config, null);

        Assert.False(enveloped);
        Assert.False(config.SecretMigrated);
        Assert.Null(config.SecretCiphertext);
        Assert.Null(config.KekKeyId);
    }
}
