using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Secrets;

/// <summary>Outcome of a single migration pass (Requirement 14.4).</summary>
/// <param name="Migrated">Secrets converted to envelope encryption during this pass.</param>
/// <param name="Failed">Secrets whose conversion failed and were skipped.</param>
public readonly record struct SecretMigrationReport(int Migrated, int Failed)
{
    /// <summary>True when the pass found nothing to do.</summary>
    public bool NothingToDo => Migrated == 0 && Failed == 0;

    public static SecretMigrationReport operator +(SecretMigrationReport a, SecretMigrationReport b)
        => new(a.Migrated + b.Migrated, a.Failed + b.Failed);
}

/// <summary>
/// Converts secrets stored under the legacy scheme to envelope-encrypted managed secrets
/// (Requirement 14). One pass covers AI provider keys, SSO OIDC client secrets and
/// export-destination SIEM auth headers.
///
/// <para>
/// For each unmigrated row the runner reads the legacy value through its existing path, protects it
/// via <see cref="ISecretProtector"/>, writes the envelope columns and sets
/// <c>SecretMigrated = true</c> (14.1). The legacy column is deliberately left intact so a row that
/// has not been converted yet — or whose conversion failed — stays fully readable (14.2). Each row is
/// saved on its own, so an individual failure is recorded and skipped without disturbing the rest of
/// the batch (14.3), and the pass returns migrated/failed counts for reporting (14.4).
/// </para>
///
/// <para>
/// Organization-scoped tables sit behind row-level security, so the runner walks organizations one at
/// a time inside an <see cref="OrgContextScope"/> rather than issuing a single cross-tenant query.
/// User-level AI keys (null organization) are handled in a pass with no org context, matching the
/// null-org branch of the RLS policy.
/// </para>
/// </summary>
public sealed class SecretMigrationRunner
{
    private readonly PlatformDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly LegacySecretCipher _legacyCipher;
    private readonly ILogger<SecretMigrationRunner> _logger;

    public SecretMigrationRunner(
        PlatformDbContext db,
        ISecretProtector protector,
        LegacySecretCipher legacyCipher,
        ILogger<SecretMigrationRunner> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _legacyCipher = legacyCipher ?? throw new ArgumentNullException(nameof(legacyCipher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Runs one migration pass over every secret-bearing table.</summary>
    public async Task<SecretMigrationReport> RunAsync(CancellationToken ct)
    {
        // User-level AI keys carry no organization; they are visible with no org context set.
        var report = await MigrateUserLevelAiKeysAsync(ct);

        var orgIds = await _db.Organizations
            .AsNoTracking()
            .Select(o => o.Id)
            .ToListAsync(ct);

        foreach (var orgId in orgIds)
        {
            ct.ThrowIfCancellationRequested();

            // Row-level security filters org-scoped tables by app.current_org; a worker has no JWT
            // claim, so the context is set explicitly for this organization's unit of work
            // (Requirement 10.3).
            using (OrgContextScope.For(orgId))
            {
                report += await MigrateOrgAiKeysAsync(orgId, ct);
                report += await MigrateSsoSecretsAsync(orgId, ct);
                report += await MigrateExportDestinationsAsync(orgId, ct);
            }
        }

        return report;
    }

    private async Task<SecretMigrationReport> MigrateUserLevelAiKeysAsync(CancellationToken ct)
    {
        var rows = await _db.AiApiKeys
            .Where(k => !k.SecretMigrated && k.OrganizationId == null
                        && k.EncryptedKey != null && k.EncryptedKey != ""
                        && k.EncryptedKey != ManagedSecretEnvelope.LegacyPlaceholder)
            .ToListAsync(ct);

        return await MigrateRowsAsync(rows, "AiApiKey", k => k.Id, k => _legacyCipher.Decrypt(k.EncryptedKey), ct);
    }

    private async Task<SecretMigrationReport> MigrateOrgAiKeysAsync(Guid orgId, CancellationToken ct)
    {
        var rows = await _db.AiApiKeys
            .Where(k => !k.SecretMigrated && k.OrganizationId == orgId
                        && k.EncryptedKey != null && k.EncryptedKey != ""
                        && k.EncryptedKey != ManagedSecretEnvelope.LegacyPlaceholder)
            .ToListAsync(ct);

        return await MigrateRowsAsync(rows, "AiApiKey", k => k.Id, k => _legacyCipher.Decrypt(k.EncryptedKey), ct);
    }

    private async Task<SecretMigrationReport> MigrateSsoSecretsAsync(Guid orgId, CancellationToken ct)
    {
        // The OIDC client secret is stored as-is by the legacy path, so reading it needs no cipher.
        var rows = await _db.SsoConfigurations
            .Where(c => !c.SecretMigrated && c.OrganizationId == orgId
                        && c.OidcClientSecret != null && c.OidcClientSecret != ""
                        && c.OidcClientSecret != ManagedSecretEnvelope.LegacyPlaceholder)
            .ToListAsync(ct);

        return await MigrateRowsAsync(rows, "SsoConfiguration", c => c.Id, c => c.OidcClientSecret!, ct);
    }

    private async Task<SecretMigrationReport> MigrateExportDestinationsAsync(Guid orgId, CancellationToken ct)
    {
        var rows = await _db.ExportDestinations
            .Where(d => !d.SecretMigrated && d.OrganizationId == orgId
                        && d.SiemAuthHeader != null && d.SiemAuthHeader != ""
                        && d.SiemAuthHeader != ManagedSecretEnvelope.LegacyPlaceholder)
            .ToListAsync(ct);

        return await MigrateRowsAsync(rows, "ExportDestination", d => d.Id, d => d.SiemAuthHeader!, ct);
    }

    /// <summary>
    /// Migrates one batch of rows, one row per save. <paramref name="readLegacy"/> is allowed to
    /// throw (a legacy blob written under different key material, for example): that row is counted
    /// as failed, left untouched — legacy column and <c>SecretMigrated = false</c> intact so it stays
    /// readable — and the batch continues (Requirements 14.2, 14.3).
    /// </summary>
    private async Task<SecretMigrationReport> MigrateRowsAsync<TEntity>(
        List<TEntity> rows,
        string entityLabel,
        Func<TEntity, Guid> idOf,
        Func<TEntity, string> readLegacy,
        CancellationToken ct)
        where TEntity : class, IEnvelopeProtectedSecret
    {
        var migrated = 0;
        var failed = 0;

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var plaintext = readLegacy(row);
                if (string.IsNullOrEmpty(plaintext))
                {
                    // Nothing to protect; not a failure, and the row keeps its legacy state.
                    continue;
                }

                var protectedSecret = await _protector.ProtectAsync(plaintext, ct);

                // Same on-row representation the read/use sites expect (Requirement 12.5). The
                // legacy column is left exactly as it was: an unmigrated row must stay readable, and
                // a converted row simply stops consulting it (Requirement 14.2).
                ManagedSecretEnvelope.Apply(row, protectedSecret);

                // Per-row save: a failure here cannot roll back rows already converted (14.3).
                await _db.SaveChangesAsync(ct);
                migrated++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;

                // Drop any half-applied envelope values so the row is not re-saved by a later write
                // in this scope; the legacy column in the database is untouched either way (14.2).
                _db.Entry(row).State = EntityState.Detached;

                // Identify the row, never the secret value.
                _logger.LogError(
                    ex,
                    "Secret migration failed for {EntityType} {EntityId}; leaving the legacy value in place and continuing.",
                    entityLabel, idOf(row));
            }
        }

        return new SecretMigrationReport(migrated, failed);
    }
}
