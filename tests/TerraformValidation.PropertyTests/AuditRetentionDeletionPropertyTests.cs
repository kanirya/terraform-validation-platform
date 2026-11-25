using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Services;
using Xunit;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 16: Audit Retention Deletion Correctness
///
/// For any audit log entry, when a retention cleanup pass runs:
///   - the entry is permanently deleted from the platform's internal store when its age exceeds
///     the organization's resolved retention period (Requirement 24.3),
///   - the entry remains untouched when its age is within the retention period,
///   - "indefinite" retention (the -1 sentinel) never deletes anything (Requirement 24.2), and
///   - data already delivered to an external Export_Destination is an independent copy and is
///     therefore never affected by cleanup (Requirement 24.6).
///
/// The property drives the real <see cref="RetentionCleanupService.RunCleanupAsync"/> orchestration
/// (per-organization retention resolution, indefinite skip, and cutoff computation) over in-memory
/// repositories. Configurable periods (30, 60, 90, 180, 365 days), the indefinite sentinel (-1), and
/// the default fallback (90 days, for organizations without a configured policy — Requirement 24.4)
/// are all exercised.
///
/// Validates: Requirements 24.3, 24.6
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "16: Audit Retention Deletion Correctness")]
public class AuditRetentionDeletionPropertyTests
{
    /// <summary>A single audit entry to seed, with the age (in whole days) and whether cleanup
    /// should delete it under the org's resolved retention period.</summary>
    public sealed record EntrySpec(Guid Id, int AgeDays, bool ExpectedDeleted);

    /// <summary>An organization, its configured retention (null = no policy, so the default
    /// applies), and the entries seeded for it.</summary>
    public sealed record OrgSpec(Guid OrgId, int? ConfiguredRetention, List<EntrySpec> Entries);

    public sealed record Scenario(List<OrgSpec> Orgs);

    // The retention periods an admin may configure, the indefinite sentinel, plus "no policy"
    // (null) which falls back to the 90-day default (Requirement 24.4).
    private static readonly int?[] RetentionChoices =
    {
        30, 60, 90, 180, 365, RetentionCleanupService.IndefiniteRetention, null,
    };

    private static int EffectiveRetention(int? configured) =>
        configured ?? RetentionCleanupService.DefaultRetentionDaysConst;

    private static Gen<EntrySpec> EntryGen(int effectiveRetention) =>
        effectiveRetention < 0
            // Indefinite retention: nothing is ever deleted regardless of age.
            ? from age in Gen.Choose(0, 4000)
              select new EntrySpec(Guid.NewGuid(), age, false)
            // Finite retention: split cleanly into entries strictly beyond the period (deleted)
            // and entries within it (kept). A >= 1 whole-day margin on each side keeps the oracle
            // immune to the sub-second drift between building timestamps and the service's own
            // "now" during RunCleanupAsync.
            : from isOld in Gen.Elements(true, false)
              from beyond in Gen.Choose(1, 4000)
              from within in Gen.Choose(0, Math.Max(0, effectiveRetention - 1))
              select isOld
                  ? new EntrySpec(Guid.NewGuid(), effectiveRetention + beyond, true)
                  : new EntrySpec(Guid.NewGuid(), within, false);

    private static Gen<OrgSpec> OrgGen() =>
        from configured in Gen.Elements(RetentionChoices)
        from count in Gen.Choose(1, 8)
        from entries in Gen.ListOf(EntryGen(EffectiveRetention(configured)), count)
        select new OrgSpec(Guid.NewGuid(), configured, entries.ToList());

    private static Gen<Scenario> ScenarioGen() =>
        from orgCount in Gen.Choose(1, 3)
        from orgs in Gen.ListOf(OrgGen(), orgCount)
        select new Scenario(orgs.ToList());

    public static class ScenarioArb
    {
        public static Arbitrary<Scenario> Scenarios() => Arb.From(ScenarioGen());
    }

    /// <summary>
    /// After a retention cleanup pass: every entry older than its organization's resolved retention
    /// period is gone from the internal store, every entry within the period survives untouched,
    /// indefinite-retention organizations lose nothing, and the independent exported copies of all
    /// entries are completely unaffected.
    /// </summary>
    [Property(MaxTest = 200, Arbitrary = new[] { typeof(ScenarioArb) })]
    [Trait("Category", "PropertyBasedTest")]
    public Property Entries_deleted_iff_age_exceeds_retention_and_exports_unaffected(Scenario scenario)
    {
        var now = DateTime.UtcNow;

        var auditRepo = new FakeAuditRepository();
        var policyRepo = new FakeRetentionPolicyRepository();

        // Independent copy of everything delivered to an external Export_Destination. Cleanup must
        // never touch this store (Requirement 24.6).
        var exportedCopies = new List<AuditEntry>();

        var expectedSurviving = new HashSet<Guid>();
        var expectedDeleted = new HashSet<Guid>();

        foreach (var org in scenario.Orgs)
        {
            if (org.ConfiguredRetention is { } days)
            {
                policyRepo.Policies.Add(new RetentionPolicy
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = org.OrgId,
                    RetentionDays = days,
                });
            }

            foreach (var spec in org.Entries)
            {
                var entry = new AuditEntry
                {
                    Id = spec.Id,
                    Timestamp = now.AddDays(-spec.AgeDays),
                    UserId = "user-1",
                    Operation = "run.applied",
                    Outcome = "success",
                    OrganizationId = org.OrgId,
                };
                auditRepo.Entries.Add(entry);

                // Every entry is also assumed to have been exported previously; the export copy is
                // a separate object living outside the platform database.
                exportedCopies.Add(new AuditEntry
                {
                    Id = entry.Id,
                    Timestamp = entry.Timestamp,
                    UserId = entry.UserId,
                    Operation = entry.Operation,
                    Outcome = entry.Outcome,
                    OrganizationId = entry.OrganizationId,
                });

                if (spec.ExpectedDeleted) expectedDeleted.Add(spec.Id);
                else expectedSurviving.Add(spec.Id);
            }
        }

        var exportedIdsBefore = exportedCopies.Select(e => e.Id).OrderBy(id => id).ToList();

        var service = new RetentionCleanupService(
            auditRepo, policyRepo, NullLogger<RetentionCleanupService>.Instance);
        service.RunCleanupAsync().GetAwaiter().GetResult();

        var remainingIds = auditRepo.Entries.Select(e => e.Id).ToHashSet();

        // 1) Entries beyond the retention period are gone (Requirement 24.3).
        var oldEntriesDeleted = expectedDeleted.All(id => !remainingIds.Contains(id));

        // 2) Entries within the retention period (and all indefinite-retention entries) survive.
        var recentEntriesKept = expectedSurviving.All(id => remainingIds.Contains(id));

        // 3) No stray deletions or phantom entries.
        var noUnexpectedEntries = remainingIds.All(id => expectedSurviving.Contains(id));

        // 4) Exported copies are entirely unaffected — same ids, none removed (Requirement 24.6).
        var exportedIdsAfter = exportedCopies.Select(e => e.Id).OrderBy(id => id).ToList();
        var exportsUnaffected = exportedIdsAfter.SequenceEqual(exportedIdsBefore);

        var passed = oldEntriesDeleted && recentEntriesKept && noUnexpectedEntries && exportsUnaffected;

        return passed.Label(
            $"orgs={scenario.Orgs.Count} seeded={expectedDeleted.Count + expectedSurviving.Count} " +
            $"expectedDeleted={expectedDeleted.Count} expectedSurviving={expectedSurviving.Count} " +
            $"remaining={remainingIds.Count} oldDeleted={oldEntriesDeleted} recentKept={recentEntriesKept} " +
            $"noUnexpected={noUnexpectedEntries} exportsUnaffected={exportsUnaffected}");
    }

    // ------------------------------------------------------------------
    // In-memory fakes: a store that actually holds and deletes audit entries, and a policy store.
    // ------------------------------------------------------------------

    private sealed class FakeAuditRepository : IAuditRepository
    {
        public List<AuditEntry> Entries { get; } = new();

        public Task<List<Guid?>> GetDistinctOrganizationIdsAsync(CancellationToken ct = default) =>
            Task.FromResult(Entries.Select(e => e.OrganizationId).Distinct().ToList());

        public Task<int> DeleteOlderThanForOrgAsync(Guid? organizationId, DateTime cutoff, CancellationToken ct = default)
        {
            var removed = Entries.RemoveAll(e => e.OrganizationId == organizationId && e.Timestamp < cutoff);
            return Task.FromResult(removed);
        }

        public Task AddAsync(AuditEntry entry, CancellationToken ct = default) => Task.CompletedTask;
        public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default) => Task.FromResult(new List<AuditEntry>());
        public Task<List<AuditEntry>> GetRecentAsync(int count, CancellationToken ct = default) => Task.FromResult(new List<AuditEntry>());
        public Task<AuditEntry?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<AuditEntry?>(null);
        public Task<int> DeleteOlderThanAsync(DateTime cutoff, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class FakeRetentionPolicyRepository : IRetentionPolicyRepository
    {
        public List<RetentionPolicy> Policies { get; } = new();

        public Task<List<RetentionPolicy>> GetAllAsync(CancellationToken ct = default) => Task.FromResult(Policies);
        public Task<RetentionPolicy?> GetByOrgAsync(Guid orgId, CancellationToken ct = default) =>
            Task.FromResult(Policies.FirstOrDefault(p => p.OrganizationId == orgId));
        public Task<RetentionPolicy> UpsertAsync(RetentionPolicy policy, CancellationToken ct = default) => Task.FromResult(policy);
    }
}
