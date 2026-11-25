using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Secrets;

namespace TerraformValidation.Tests.Unit.Secrets;

/// <summary>
/// Covers the secret migration backfill (Requirement 14): legacy values are converted to envelope
/// encryption and marked migrated (14.1), legacy columns are left readable (14.2), an individual
/// failure is recorded and skipped without stopping the batch (14.3), and each pass reports
/// migrated/failed counts (14.4).
///
/// The real <see cref="SecretProtector"/> over <see cref="LocalDevKmsProvider"/> is used so the full
/// protect/unprotect path is exercised rather than stubbed.
/// </summary>
public class SecretMigrationRunnerTests
{
    private const string LegacyKeyMaterial = "secret-migration-tests-key";

    private static readonly LegacySecretCipher Cipher = new(LegacyKeyMaterial);

    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"secret-migration-{Guid.NewGuid():N}")
            .Options);

    private static ISecretProtector NewProtector() =>
        new SecretProtector(
            new LocalDevKmsProvider(
                new Application.Configuration.Secrets { KmsProvider = "local-dev", KekKeyId = "migration-test-kek" },
                NullLogger<LocalDevKmsProvider>.Instance),
            NullLogger<SecretProtector>.Instance);

    private static SecretMigrationRunner NewRunner(PlatformDbContext db, ISecretProtector protector) =>
        new(db, protector, Cipher, NullLogger<SecretMigrationRunner>.Instance);

    private static Guid SeedOrganization(PlatformDbContext db)
    {
        var orgId = Guid.NewGuid();
        db.Organizations.Add(new Organization
        {
            Id = orgId,
            Name = "Migration Test Org",
            Slug = $"migration-test-{orgId:N}",
            CreatedAt = DateTime.UtcNow
        });
        return orgId;
    }

    [Fact]
    public async Task MigratesLegacySecrets_MarksThemMigrated_AndLeavesLegacyValuesReadable()
    {
        using var db = NewDb();
        var protector = NewProtector();
        var orgId = SeedOrganization(db);

        const string apiKeyPlaintext = "sk-live-abc123";
        const string clientSecretPlaintext = "oidc-client-secret";
        const string authHeaderPlaintext = "Bearer siem-token";

        var legacyEncryptedKey = Cipher.Encrypt(apiKeyPlaintext);

        db.AiApiKeys.Add(new AiApiKey
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            ProviderId = "claude",
            EncryptedKey = legacyEncryptedKey,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        db.SsoConfigurations.Add(new SsoConfiguration
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Protocol = "oidc",
            OidcClientId = "client-id",
            OidcClientSecret = clientSecretPlaintext,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        db.ExportDestinations.Add(new ExportDestination
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            DestinationType = "siem",
            Name = "siem-dest",
            SiemWebhookUrl = "https://siem.example.com/ingest",
            SiemAuthHeader = authHeaderPlaintext,
            SiemPayloadFormat = "json",
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var report = await NewRunner(db, protector).RunAsync(CancellationToken.None);

        // 14.4: the pass reports what it did.
        Assert.Equal(3, report.Migrated);
        Assert.Equal(0, report.Failed);

        var key = await db.AiApiKeys.SingleAsync();
        var sso = await db.SsoConfigurations.SingleAsync();
        var dest = await db.ExportDestinations.SingleAsync();

        // 14.1: every row is now envelope-encrypted and marked migrated.
        foreach (IEnvelopeProtectedSecret holder in new IEnvelopeProtectedSecret[] { key, sso, dest })
        {
            Assert.True(holder.SecretMigrated);
            Assert.True(ManagedSecretEnvelope.HasEnvelope(holder));
        }

        // The envelope round-trips back to the original plaintext.
        Assert.Equal(apiKeyPlaintext, await protector.UnprotectAsync(ManagedSecretEnvelope.ToProtectedSecret(key), CancellationToken.None));
        Assert.Equal(clientSecretPlaintext, await protector.UnprotectAsync(ManagedSecretEnvelope.ToProtectedSecret(sso), CancellationToken.None));
        Assert.Equal(authHeaderPlaintext, await protector.UnprotectAsync(ManagedSecretEnvelope.ToProtectedSecret(dest), CancellationToken.None));

        // 14.2: the legacy columns are untouched by the migration.
        Assert.Equal(legacyEncryptedKey, key.EncryptedKey);
        Assert.Equal(clientSecretPlaintext, sso.OidcClientSecret);
        Assert.Equal(authHeaderPlaintext, dest.SiemAuthHeader);
    }

    [Fact]
    public async Task MigratesUserLevelAiKeys_ThatHaveNoOrganization()
    {
        using var db = NewDb();
        var protector = NewProtector();

        db.AiApiKeys.Add(new AiApiKey
        {
            Id = Guid.NewGuid(),
            OrganizationId = null,
            UserId = Guid.NewGuid(),
            ProviderId = "openai",
            EncryptedKey = Cipher.Encrypt("personal-key"),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var report = await NewRunner(db, protector).RunAsync(CancellationToken.None);

        Assert.Equal(1, report.Migrated);
        Assert.Equal(0, report.Failed);

        var key = await db.AiApiKeys.SingleAsync();
        Assert.True(key.SecretMigrated);
        Assert.Equal("personal-key", await protector.UnprotectAsync(ManagedSecretEnvelope.ToProtectedSecret(key), CancellationToken.None));
    }

    [Fact]
    public async Task IndividualFailure_IsRecordedAndSkipped_WhileTheRestOfTheBatchMigrates()
    {
        using var db = NewDb();
        var protector = NewProtector();
        var orgId = SeedOrganization(db);

        // A legacy blob that this cipher cannot read (written under different key material).
        const string undecryptable = "bm90LWEtdmFsaWQtbGVnYWN5LWJsb2ItYXQtYWxsLXJlYWxseQ==";
        var goodBlob = Cipher.Encrypt("good-key");

        var badId = Guid.NewGuid();
        var goodId = Guid.NewGuid();

        db.AiApiKeys.AddRange(
            new AiApiKey
            {
                Id = badId,
                OrganizationId = orgId,
                ProviderId = "deepseek",
                EncryptedKey = undecryptable,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            },
            new AiApiKey
            {
                Id = goodId,
                OrganizationId = orgId,
                ProviderId = "gemini",
                EncryptedKey = goodBlob,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        await db.SaveChangesAsync();

        var report = await NewRunner(db, protector).RunAsync(CancellationToken.None);

        // 14.3 + 14.4: the failure is counted, the remaining secret still migrates.
        Assert.Equal(1, report.Migrated);
        Assert.Equal(1, report.Failed);

        var bad = await db.AiApiKeys.AsNoTracking().SingleAsync(k => k.Id == badId);
        var good = await db.AiApiKeys.AsNoTracking().SingleAsync(k => k.Id == goodId);

        // 14.2: the failed row keeps its legacy value and stays unmigrated, so it remains readable.
        Assert.False(bad.SecretMigrated);
        Assert.Equal(undecryptable, bad.EncryptedKey);
        Assert.Null(bad.SecretCiphertext);

        Assert.True(good.SecretMigrated);
        Assert.Equal(goodBlob, good.EncryptedKey);
    }

    [Fact]
    public async Task AlreadyMigratedRows_AreLeftAlone_AndAnEmptyPassReportsNothingToDo()
    {
        using var db = NewDb();
        var protector = NewProtector();
        var orgId = SeedOrganization(db);

        db.AiApiKeys.Add(new AiApiKey
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            ProviderId = "claude",
            EncryptedKey = Cipher.Encrypt("already-there"),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var runner = NewRunner(db, protector);
        var first = await runner.RunAsync(CancellationToken.None);
        var ciphertextAfterFirstPass = (await db.AiApiKeys.SingleAsync()).SecretCiphertext;

        var second = await runner.RunAsync(CancellationToken.None);

        Assert.Equal(1, first.Migrated);
        Assert.True(second.NothingToDo);
        Assert.Equal(0, second.Migrated);
        Assert.Equal(0, second.Failed);

        // A second pass must not re-protect an already migrated row.
        Assert.Equal(ciphertextAfterFirstPass, (await db.AiApiKeys.SingleAsync()).SecretCiphertext);
    }
}
