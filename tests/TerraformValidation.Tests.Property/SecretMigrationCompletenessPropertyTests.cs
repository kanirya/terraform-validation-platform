using FsCheck;
using FsCheck.Fluent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Secrets;
using SecretsOptions = TerraformValidation.Application.Configuration.Secrets;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 14: Secret migration completeness
///
/// *For any* batch of existing legacy secrets with an arbitrary mix of convertible and failing
/// entries, migration converts every convertible secret to an envelope-encrypted form that decrypts
/// back to its original plaintext, records each failure without aborting the batch, leaves
/// not-yet-migrated secrets readable, and reports migrated and failed counts that sum to the total.
///
/// The generated batch spreads rows over all three secret-bearing tables (<see cref="AiApiKey"/>,
/// <see cref="SsoConfiguration"/>, <see cref="ExportDestination"/>) and several organizations, and
/// includes user-level AI keys with no organization. Each row is one of:
/// a readable legacy secret, an already-migrated row, an undecryptable legacy blob, an empty legacy
/// value, or a legacy blob that decrypts to the empty string.
///
/// Only AI keys can be undecryptable: the SSO client secret and the SIEM auth header are stored
/// as-is by the legacy write path, so reading them cannot fail.
///
/// Component under test: <see cref="SecretMigrationRunner"/> over EF-InMemory, with the real
/// <see cref="SecretProtector"/> and <see cref="LocalDevKmsProvider"/> so the envelope path is
/// exercised rather than stubbed.
///
/// Validates: Requirements 14.1, 14.2, 14.3, 14.4
/// </summary>
public class SecretMigrationCompletenessPropertyTests
{
    private const string LegacyKeyMaterial = "secret-migration-property-key";

    private static readonly LegacySecretCipher Cipher = new(LegacyKeyMaterial);

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 14")]
    public FsCheck.Property Migration_ConvertsEveryReadableSecret_RecordsFailures_AndLeavesLegacyValuesReadable()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var dbName = $"secret-migration-prop-{Guid.NewGuid():N}";
            var protector = NewProtector();

            List<SeededRow> seeded;
            using (var seedDb = NewDb(dbName))
            {
                seeded = Seed(seedDb, scenario, protector);
            }

            var expectedMigrated = seeded.Count(r => r.Kind == RowKind.LegacyReadable);
            var expectedFailed = seeded.Count(r => r.Kind == RowKind.Undecryptable);

            SecretMigrationReport first;
            SecretMigrationReport second;
            using (var runDb = NewDb(dbName))
            {
                var runner = new SecretMigrationRunner(
                    runDb, protector, Cipher, NullLogger<SecretMigrationRunner>.Instance);

                first = Await(runner.RunAsync(CancellationToken.None));
            }

            // Requirement 14.4: the pass reports exactly what it did, and the two counts together
            // account for every row that carried a legacy secret worth converting.
            Assert.Equal(expectedMigrated, first.Migrated);
            Assert.Equal(expectedFailed, first.Failed);
            Assert.Equal(
                seeded.Count(r => r.Kind is RowKind.LegacyReadable or RowKind.Undecryptable),
                first.Migrated + first.Failed);

            using (var checkDb = NewDb(dbName))
            {
                foreach (var row in seeded)
                {
                    AssertRowAfterMigration(checkDb, row, protector);
                }
            }

            // Snapshot the envelope bytes so a second pass can be shown not to re-protect anything.
            Dictionary<Guid, byte[]> ciphertextAfterFirstPass;
            using (var snapshotDb = NewDb(dbName))
            {
                ciphertextAfterFirstPass = seeded
                    .Where(r => r.Kind is RowKind.LegacyReadable or RowKind.AlreadyMigrated)
                    .ToDictionary(r => r.Id, r => Load(snapshotDb, r).SecretCiphertext!);
            }

            using (var secondDb = NewDb(dbName))
            {
                var runner = new SecretMigrationRunner(
                    secondDb, protector, Cipher, NullLogger<SecretMigrationRunner>.Instance);

                second = Await(runner.RunAsync(CancellationToken.None));
            }

            // Requirement 14.4: nothing is left to convert on a second pass. Rows whose legacy blob
            // cannot be read are still there — untouched and still counted as failures — so the pass
            // is only "nothing to do" when the first pass had no failures.
            Assert.Equal(0, second.Migrated);
            Assert.Equal(expectedFailed, second.Failed);
            Assert.Equal(expectedFailed == 0, second.NothingToDo);

            using (var checkDb = NewDb(dbName))
            {
                foreach (var (id, ciphertext) in ciphertextAfterFirstPass)
                {
                    var row = seeded.Single(r => r.Id == id);
                    Assert.Equal(ciphertext, Load(checkDb, row).SecretCiphertext);
                }

                // The failed and skipped rows survive a repeated pass unchanged too.
                foreach (var row in seeded.Where(r => r.Kind is RowKind.Undecryptable
                                                         or RowKind.EmptyValue
                                                         or RowKind.LegacyEmptyPlaintext))
                {
                    AssertRowAfterMigration(checkDb, row, protector);
                }
            }

            return true.ToProperty().Label(
                $"orgs={scenario.Orgs.Count}, rows={seeded.Count}, " +
                $"migrated={expectedMigrated}, failed={expectedFailed}, " +
                $"alreadyMigrated={seeded.Count(r => r.Kind == RowKind.AlreadyMigrated)}, " +
                $"skipped={seeded.Count(r => r.Kind is RowKind.EmptyValue or RowKind.LegacyEmptyPlaintext)}");
        });
    }

    // ---------------------------------------------------------------------------------------
    // Per-row assertions
    // ---------------------------------------------------------------------------------------

    private static void AssertRowAfterMigration(PlatformDbContext db, SeededRow row, ISecretProtector protector)
    {
        var holder = Load(db, row);
        var legacy = LegacyValueOf(holder, row.Table);

        switch (row.Kind)
        {
            case RowKind.LegacyReadable:
                // Requirement 14.1: converted to an envelope that decrypts back to the original.
                Assert.True(holder.SecretMigrated);
                Assert.True(ManagedSecretEnvelope.HasEnvelope(holder));
                Assert.Equal(
                    row.Plaintext,
                    Await(protector.UnprotectAsync(ManagedSecretEnvelope.ToProtectedSecret(holder), CancellationToken.None)));

                // Requirement 14.2: the legacy column is left exactly as it was.
                Assert.Equal(row.LegacyValue, legacy);
                break;

            case RowKind.AlreadyMigrated:
                // An already-converted row is not re-protected; its envelope still round-trips.
                Assert.True(holder.SecretMigrated);
                Assert.Equal(row.Ciphertext, holder.SecretCiphertext);
                Assert.Equal(
                    row.Plaintext,
                    Await(protector.UnprotectAsync(ManagedSecretEnvelope.ToProtectedSecret(holder), CancellationToken.None)));
                Assert.Equal(row.LegacyValue, legacy);
                break;

            case RowKind.Undecryptable:
                // Requirement 14.3: counted as failed and left alone — no partial envelope written.
                Assert.False(holder.SecretMigrated);
                Assert.Null(holder.SecretCiphertext);
                Assert.Null(holder.DekWrapped);

                // Requirement 14.2: the legacy value is still there for the legacy read path.
                Assert.Equal(row.LegacyValue, legacy);
                break;

            case RowKind.EmptyValue:
                // Nothing to protect: not a failure, and the row keeps its legacy state.
                Assert.False(holder.SecretMigrated);
                Assert.Null(holder.SecretCiphertext);
                Assert.Equal(row.LegacyValue, legacy);
                break;

            case RowKind.LegacyEmptyPlaintext:
                Assert.False(holder.SecretMigrated);
                Assert.Null(holder.SecretCiphertext);
                Assert.Equal(row.LegacyValue, legacy);

                // Requirement 14.2: an unmigrated blob is still readable through the legacy path.
                Assert.Equal(string.Empty, Cipher.Decrypt(legacy!));
                break;

            default:
                throw new InvalidOperationException($"Unhandled row kind {row.Kind}.");
        }
    }

    private static IEnvelopeProtectedSecret Load(PlatformDbContext db, SeededRow row) => row.Table switch
    {
        SecretTable.AiApiKey => db.AiApiKeys.AsNoTracking().Single(k => k.Id == row.Id),
        SecretTable.SsoConfiguration => db.SsoConfigurations.AsNoTracking().Single(c => c.Id == row.Id),
        SecretTable.ExportDestination => db.ExportDestinations.AsNoTracking().Single(d => d.Id == row.Id),
        _ => throw new InvalidOperationException($"Unhandled table {row.Table}."),
    };

    private static string? LegacyValueOf(IEnvelopeProtectedSecret holder, SecretTable table) => table switch
    {
        SecretTable.AiApiKey => ((AiApiKey)holder).EncryptedKey,
        SecretTable.SsoConfiguration => ((SsoConfiguration)holder).OidcClientSecret,
        SecretTable.ExportDestination => ((ExportDestination)holder).SiemAuthHeader,
        _ => throw new InvalidOperationException($"Unhandled table {table}."),
    };

    // ---------------------------------------------------------------------------------------
    // Seeding
    // ---------------------------------------------------------------------------------------

    private static List<SeededRow> Seed(PlatformDbContext db, Scenario scenario, ISecretProtector protector)
    {
        var seeded = new List<SeededRow>();

        // User-level AI keys carry no organization at all.
        foreach (var spec in scenario.UserKeys)
        {
            seeded.Add(AddAiKey(db, spec, organizationId: null, protector));
        }

        foreach (var org in scenario.Orgs)
        {
            var orgId = Guid.NewGuid();
            db.Organizations.Add(new Organization
            {
                Id = orgId,
                Name = $"Org {orgId:N}",
                Slug = $"org-{orgId:N}",
                CreatedAt = DateTime.UtcNow
            });

            foreach (var spec in org.AiKeys)
            {
                seeded.Add(AddAiKey(db, spec, orgId, protector));
            }

            foreach (var spec in org.SsoConfigurations)
            {
                seeded.Add(AddSsoConfiguration(db, spec, orgId, protector));
            }

            foreach (var spec in org.Destinations)
            {
                seeded.Add(AddExportDestination(db, spec, orgId, protector));
            }
        }

        db.SaveChanges();
        return seeded;
    }

    private static SeededRow AddAiKey(PlatformDbContext db, SecretSpec spec, Guid? organizationId, ISecretProtector protector)
    {
        // EncryptedKey is non-nullable, so an "empty" legacy value is the empty string.
        var legacy = spec.Kind switch
        {
            RowKind.LegacyReadable => Cipher.Encrypt(spec.Plaintext),
            RowKind.LegacyEmptyPlaintext => Cipher.Encrypt(string.Empty),
            RowKind.Undecryptable => spec.UndecryptableBlob,
            RowKind.EmptyValue => string.Empty,
            RowKind.AlreadyMigrated => ManagedSecretEnvelope.LegacyPlaceholder,
            _ => throw new InvalidOperationException($"Unhandled row kind {spec.Kind}."),
        };

        var entity = new AiApiKey
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            UserId = organizationId is null ? Guid.NewGuid() : null,
            ProviderId = spec.Discriminator,
            EncryptedKey = legacy,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        db.AiApiKeys.Add(entity);
        return Finish(entity, SecretTable.AiApiKey, spec, legacy, protector);
    }

    private static SeededRow AddSsoConfiguration(PlatformDbContext db, SecretSpec spec, Guid orgId, ISecretProtector protector)
    {
        var legacy = LegacyValueForNullableColumn(spec);

        var entity = new SsoConfiguration
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            Protocol = "oidc",
            OidcClientId = $"client-{spec.Discriminator}",
            OidcClientSecret = legacy,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        db.SsoConfigurations.Add(entity);
        return Finish(entity, SecretTable.SsoConfiguration, spec, legacy, protector);
    }

    private static SeededRow AddExportDestination(PlatformDbContext db, SecretSpec spec, Guid orgId, ISecretProtector protector)
    {
        var legacy = LegacyValueForNullableColumn(spec);

        var entity = new ExportDestination
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            DestinationType = "siem",
            Name = $"siem-{spec.Discriminator}",
            SiemWebhookUrl = "https://siem.example.com/ingest",
            SiemAuthHeader = legacy,
            SiemPayloadFormat = "json",
            CreatedAt = DateTime.UtcNow
        };

        db.ExportDestinations.Add(entity);
        return Finish(entity, SecretTable.ExportDestination, spec, legacy, protector);
    }

    /// <summary>
    /// The SSO client secret and the SIEM auth header are stored as plaintext by the legacy write
    /// path, and both columns are nullable, so an "empty" legacy value is either null or "".
    /// </summary>
    private static string? LegacyValueForNullableColumn(SecretSpec spec) => spec.Kind switch
    {
        RowKind.LegacyReadable => spec.Plaintext,
        RowKind.EmptyValue => spec.UseNullForEmpty ? null : string.Empty,
        RowKind.AlreadyMigrated => ManagedSecretEnvelope.LegacyPlaceholder,
        _ => throw new InvalidOperationException($"Row kind {spec.Kind} does not apply to a plaintext legacy column."),
    };

    /// <summary>
    /// Applies a real envelope to rows seeded as already migrated, then records what the row looked
    /// like before the migration pass so it can be compared afterwards.
    /// </summary>
    private static SeededRow Finish(
        IEnvelopeProtectedSecret entity,
        SecretTable table,
        SecretSpec spec,
        string? legacy,
        ISecretProtector protector)
    {
        byte[]? ciphertext = null;
        if (spec.Kind == RowKind.AlreadyMigrated)
        {
            var protectedSecret = Await(protector.ProtectAsync(spec.Plaintext, CancellationToken.None));
            ManagedSecretEnvelope.Apply(entity, protectedSecret);
            ciphertext = protectedSecret.Ciphertext;
        }

        var id = table switch
        {
            SecretTable.AiApiKey => ((AiApiKey)entity).Id,
            SecretTable.SsoConfiguration => ((SsoConfiguration)entity).Id,
            SecretTable.ExportDestination => ((ExportDestination)entity).Id,
            _ => throw new InvalidOperationException($"Unhandled table {table}."),
        };

        return new SeededRow(id, table, spec.Kind, legacy, spec.Plaintext, ciphertext);
    }

    // ---------------------------------------------------------------------------------------
    // Construction
    // ---------------------------------------------------------------------------------------

    private static PlatformDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase(name)
            .Options);

    private static ISecretProtector NewProtector() =>
        new SecretProtector(
            new LocalDevKmsProvider(
                new SecretsOptions { KmsProvider = "local-dev", KekKeyId = "migration-property-kek" },
                NullLogger<LocalDevKmsProvider>.Instance),
            NullLogger<SecretProtector>.Instance);

    private static T Await<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // ---------------------------------------------------------------------------------------
    // Model
    // ---------------------------------------------------------------------------------------

    private enum SecretTable
    {
        AiApiKey,
        SsoConfiguration,
        ExportDestination,
    }

    private enum RowKind
    {
        /// <summary>A legacy value the migration can read: it must be converted.</summary>
        LegacyReadable,

        /// <summary>Already converted by an earlier pass: it must be left alone.</summary>
        AlreadyMigrated,

        /// <summary>A legacy blob this cipher cannot read: it must be counted as failed.</summary>
        Undecryptable,

        /// <summary>No legacy secret stored at all: neither migrated nor failed.</summary>
        EmptyValue,

        /// <summary>A readable legacy blob whose plaintext is empty: nothing to protect.</summary>
        LegacyEmptyPlaintext,
    }

    private sealed record SecretSpec(
        RowKind Kind,
        string Plaintext,
        string UndecryptableBlob,
        bool UseNullForEmpty,
        string Discriminator);

    private sealed record OrgSpec(
        IReadOnlyList<SecretSpec> AiKeys,
        IReadOnlyList<SecretSpec> SsoConfigurations,
        IReadOnlyList<SecretSpec> Destinations);

    private sealed record Scenario(IReadOnlyList<OrgSpec> Orgs, IReadOnlyList<SecretSpec> UserKeys);

    private sealed record SeededRow(
        Guid Id,
        SecretTable Table,
        RowKind Kind,
        string? LegacyValue,
        string Plaintext,
        byte[]? Ciphertext);

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <summary>Kinds an AI key row can take; only this table reads its legacy value through a cipher.</summary>
    private static readonly RowKind[] AiKeyKinds =
    [
        RowKind.LegacyReadable,
        RowKind.LegacyReadable,
        RowKind.AlreadyMigrated,
        RowKind.Undecryptable,
        RowKind.EmptyValue,
        RowKind.LegacyEmptyPlaintext,
    ];

    /// <summary>Kinds available where the legacy column holds the secret verbatim.</summary>
    private static readonly RowKind[] PlaintextColumnKinds =
    [
        RowKind.LegacyReadable,
        RowKind.LegacyReadable,
        RowKind.AlreadyMigrated,
        RowKind.EmptyValue,
    ];

    /// <summary>
    /// One to three organizations plus zero to three user-level AI keys, with a mixed batch of rows
    /// per organization across all three secret-bearing tables.
    /// </summary>
    private static Gen<Scenario> ScenarioGen() =>
        Gen.Choose(1, 3).SelectMany(orgCount =>
            Gen.ListOf(OrgSpecGen(), orgCount).SelectMany(orgs =>
                Gen.Choose(0, 3).SelectMany(userKeyCount =>
                    Gen.ListOf(SecretSpecGen(AiKeyKinds), userKeyCount)
                        .Select(userKeys => new Scenario(
                            orgs.ToList(),
                            userKeys.ToList())))));

    private static Gen<OrgSpec> OrgSpecGen() =>
        // At most one SSO configuration per organization, matching how the platform stores it.
        Gen.Choose(0, 4).SelectMany(aiCount =>
            Gen.Choose(0, 1).SelectMany(ssoCount =>
                Gen.Choose(0, 3).SelectMany(destCount =>
                    Gen.ListOf(SecretSpecGen(AiKeyKinds), aiCount).SelectMany(aiKeys =>
                        Gen.ListOf(SecretSpecGen(PlaintextColumnKinds), ssoCount).SelectMany(ssos =>
                            Gen.ListOf(SecretSpecGen(PlaintextColumnKinds), destCount)
                                .Select(dests => new OrgSpec(
                                    aiKeys.ToList(),
                                    ssos.ToList(),
                                    dests.ToList())))))));

    private static Gen<SecretSpec> SecretSpecGen(RowKind[] kinds) =>
        Gen.Elements(kinds).SelectMany(kind =>
            PlaintextGen().SelectMany(plaintext =>
                UndecryptableBlobGen().SelectMany(blob =>
                    ArbMap.Default.GeneratorFor<bool>().Select(useNull =>
                        new SecretSpec(kind, plaintext, blob, useNull, Guid.NewGuid().ToString("N")[..8])))));

    /// <summary>
    /// Non-empty secret payloads: realistic credentials, awkward whitespace and unicode, plus
    /// generated strings. Empty plaintext is modelled by its own row kind, and the enveloped marker
    /// is excluded because it is a sentinel rather than a secret.
    /// </summary>
    private static Gen<string> PlaintextGen() =>
        Gen.Choose(0, 2).SelectMany(bucket => bucket switch
        {
            0 => Gen.Elements(
                "a",
                "sk-live-0123456789abcdef",
                "Bearer siem-ingest-token",
                "oidc-client-secret",
                "p@ssw0rd with spaces\tand\ttabs",
                "clé-secrète-Ünïcødé-🔐",
                "line1\nline2\r\nline3",
                new string('x', 1024)),

            // Generated payloads over a wide-but-safe code-point range. Surrogates are excluded:
            // the legacy cipher and the protector both store UTF-8 bytes, so a lone surrogate could
            // never survive any UTF-8 round-trip regardless of migration.
            _ => Gen.Choose(1, 96).SelectMany(length =>
                Gen.ListOf(Gen.Choose(0x20, 0x24F).Select(c => (char)c), length)
                    .Select(chars => Normalize(new string(chars.ToArray())))),
        });

    /// <summary>Keeps the payload a genuine, distinguishable secret value.</summary>
    private static string Normalize(string raw)
        => raw == ManagedSecretEnvelope.LegacyPlaceholder ? raw + "-x" : raw;

    /// <summary>
    /// Legacy blobs the cipher cannot read, so the failure is deterministic rather than
    /// probabilistic: base64 payloads too short to hold an IV and ciphertext, payloads whose
    /// ciphertext is not a whole number of AES blocks, and values that are not base64 at all.
    /// </summary>
    private static Gen<string> UndecryptableBlobGen() =>
        Gen.Choose(0, 1).SelectMany(bucket => bucket switch
        {
            0 => Gen.Choose(1, 31).SelectMany(length =>
                Gen.ListOf(Gen.Choose(0, 255).Select(b => (byte)b), length)
                    .Select(bytes => Convert.ToBase64String(bytes.ToArray()))),

            _ => Gen.Elements(
                "not-base64-at-all!!",
                "%%%%",
                "***not a legacy blob***",
                "\u0001\u0002 not base64"),
        });
}
