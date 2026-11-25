using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Tests.Unit.Persistence;

/// <summary>
/// Pins the managed-secret envelope columns added by the <c>AddManagedSecretColumns</c> migration
/// (Requirements 12.5, 14.2). Each secret-bearing table carries the ciphertext/nonce/auth-tag,
/// wrapped DEK, KEK identity and a migration flag; the legacy plaintext-column mapping must survive
/// unchanged so unmigrated secrets stay readable while the backfill runs (14.2).
/// </summary>
public class ManagedSecretColumnsTests
{
    private static readonly string[] EnvelopeColumns =
    [
        "secret_ciphertext",
        "secret_nonce",
        "secret_auth_tag",
        "dek_wrapped",
        "kek_key_id",
        "kek_version",
        "secret_migrated"
    ];

    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"managed-secret-columns-{Guid.NewGuid():N}")
            .Options);

    private static IReadOnlyCollection<string> ColumnNames<TEntity>(PlatformDbContext db) where TEntity : class =>
        db.Model.FindEntityType(typeof(TEntity))!
            .GetProperties()
            .Select(p => p.GetColumnName())
            .ToList();

    [Theory]
    [InlineData(typeof(AiApiKey))]
    [InlineData(typeof(SsoConfiguration))]
    [InlineData(typeof(ExportDestination))]
    public void SecretBearingEntity_MapsAllEnvelopeColumns(Type entityType)
    {
        using var db = NewDb();
        var columns = db.Model.FindEntityType(entityType)!
            .GetProperties()
            .Select(p => p.GetColumnName())
            .ToList();

        foreach (var expected in EnvelopeColumns)
        {
            Assert.Contains(expected, columns);
        }
    }

    [Fact]
    public void EnvelopeColumns_AreNullable_ExceptSecretMigratedFlag()
    {
        using var db = NewDb();
        var entity = db.Model.FindEntityType(typeof(AiApiKey))!;

        foreach (var column in EnvelopeColumns.Where(c => c != "secret_migrated"))
        {
            Assert.True(
                entity.GetProperties().Single(p => p.GetColumnName() == column).IsNullable,
                $"{column} must be nullable so unmigrated rows can leave it empty.");
        }

        var migrated = entity.GetProperties().Single(p => p.GetColumnName() == "secret_migrated");
        Assert.False(migrated.IsNullable);
        Assert.Equal(false, migrated.GetDefaultValue());
    }

    [Fact]
    public void LegacySecretColumns_StillMapped_SoUnmigratedSecretsRemainReadable()
    {
        using var db = NewDb();

        Assert.Contains("encrypted_key", ColumnNames<AiApiKey>(db));
        Assert.Contains("oidc_client_secret", ColumnNames<SsoConfiguration>(db));
        Assert.Contains("siem_auth_header", ColumnNames<ExportDestination>(db));
    }
}
