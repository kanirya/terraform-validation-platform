using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Enforces audit log retention policies against the platform's internal audit store
/// (Requirement 24). Each organization's audit entries are deleted once their age exceeds the
/// organization's configured retention period. Organizations without an explicit policy use the
/// <see cref="DefaultRetentionDays"/> default (Requirement 24.4), and organizations configured as
/// "indefinite" (<see cref="IndefiniteRetention"/>) are never cleaned (Requirement 24.2).
///
/// Deletion targets only the platform database. Audit data already delivered to external
/// Export_Destinations is an independent copy held outside the platform and is therefore
/// unaffected by cleanup (Requirement 24.6).
/// </summary>
public class RetentionCleanupService : IRetentionCleanupService
{
    /// <summary>Retention period, in days, applied to organizations with no configured policy.</summary>
    public const int DefaultRetentionDaysConst = 90;

    /// <summary>Sentinel retention value meaning entries are retained indefinitely (never deleted).</summary>
    public const int IndefiniteRetention = -1;

    private static readonly int[] AllowedPeriods = { 30, 60, 90, 180, 365 };

    private readonly IAuditRepository _auditRepo;
    private readonly IRetentionPolicyRepository _policyRepo;
    private readonly ILogger<RetentionCleanupService> _logger;

    public RetentionCleanupService(
        IAuditRepository auditRepo,
        IRetentionPolicyRepository policyRepo,
        ILogger<RetentionCleanupService> logger)
    {
        _auditRepo = auditRepo;
        _policyRepo = policyRepo;
        _logger = logger;
    }

    public IReadOnlyCollection<int> AllowedRetentionPeriods => AllowedPeriods;

    public int DefaultRetentionDays => DefaultRetentionDaysConst;

    public bool IsAllowedRetentionPeriod(int days) =>
        days == IndefiniteRetention || AllowedPeriods.Contains(days);

    /// <summary>
    /// Resolves the retention period for an organization: its configured value, or the default
    /// when no policy exists (Requirement 24.4).
    /// </summary>
    public static int ResolveRetentionDays(int? configuredDays) =>
        configuredDays ?? DefaultRetentionDaysConst;

    /// <summary>
    /// Returns true when an audit entry with the given timestamp should be deleted under a
    /// retention period of <paramref name="retentionDays"/> as of <paramref name="now"/>. Indefinite
    /// retention (negative values) never deletes; otherwise an entry is deleted when its age
    /// strictly exceeds the retention period (Requirement 24.3, Property 16).
    /// </summary>
    public static bool ShouldDelete(DateTime entryTimestamp, DateTime now, int retentionDays)
    {
        if (retentionDays < 0) return false; // indefinite
        return entryTimestamp < GetCutoff(now, retentionDays);
    }

    /// <summary>
    /// The cutoff timestamp for a retention period: entries strictly older than this are deleted.
    /// </summary>
    public static DateTime GetCutoff(DateTime now, int retentionDays) => now.AddDays(-retentionDays);

    public async Task<RetentionCleanupResult> RunCleanupAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        // Map each organization to its configured retention period (Requirement 24.1, 24.2).
        var policies = await _policyRepo.GetAllAsync(ct);
        var retentionByOrg = policies
            .GroupBy(p => p.OrganizationId)
            .ToDictionary(g => g.Key, g => g.First().RetentionDays);

        var orgIds = await _auditRepo.GetDistinctOrganizationIdsAsync(ct);

        var evaluated = 0;
        var cleaned = 0;
        var totalDeleted = 0;

        foreach (var orgId in orgIds)
        {
            ct.ThrowIfCancellationRequested();
            evaluated++;

            var retentionDays = ResolveOrgRetentionDays(orgId, retentionByOrg);

            // Indefinite retention: never delete (Requirement 24.2).
            if (retentionDays < 0)
            {
                continue;
            }

            var cutoff = GetCutoff(now, retentionDays);

            // This worker deletes on behalf of one organization at a time, so the org context is set
            // explicitly before touching the org-scoped audit table; the RLS policy on audit_logs
            // then confines the delete to that organization's rows (Requirement 10.3). Entries with
            // no organization are cleaned with no context set, which matches the NULL-org branch of
            // the policy. Only touches the platform database; exported copies are unaffected
            // (Requirement 24.6).
            int deleted;
            using (OrgContextScope.ForOrNone(orgId))
            {
                deleted = await _auditRepo.DeleteOlderThanForOrgAsync(orgId, cutoff, ct);
            }

            if (deleted > 0)
            {
                cleaned++;
                totalDeleted += deleted;
                _logger.LogInformation(
                    "Retention cleanup deleted {Deleted} audit entries for organization {OrganizationId} older than {Cutoff:o} ({RetentionDays} day retention)",
                    deleted, orgId, cutoff, retentionDays);
            }
        }

        if (totalDeleted > 0)
        {
            _logger.LogInformation(
                "Retention cleanup evaluated {Evaluated} organizations and deleted {TotalDeleted} audit entries across {Cleaned} organizations",
                evaluated, totalDeleted, cleaned);
        }

        return new RetentionCleanupResult(evaluated, cleaned, totalDeleted);
    }

    private static int ResolveOrgRetentionDays(Guid? orgId, IReadOnlyDictionary<Guid, int> retentionByOrg)
    {
        if (orgId is { } id && retentionByOrg.TryGetValue(id, out var configured))
        {
            return configured;
        }

        // Organizations (or org-less entries) without a policy use the default (Requirement 24.4).
        return DefaultRetentionDaysConst;
    }
}
