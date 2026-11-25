using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Domain.Interfaces;

public interface IAuditRepository
{
    Task AddAsync(AuditEntry entry, CancellationToken ct = default);
    Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default);
    Task<List<AuditEntry>> GetRecentAsync(int count, CancellationToken ct = default);
    Task<AuditEntry?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<int> DeleteOlderThanAsync(DateTime cutoff, CancellationToken ct = default);

    /// <summary>
    /// Returns the distinct organization identifiers present across all audit entries. A null
    /// element indicates entries that are not associated with any organization. Used by
    /// retention cleanup to enforce per-organization retention periods.
    /// </summary>
    Task<List<Guid?>> GetDistinctOrganizationIdsAsync(CancellationToken ct = default);

    /// <summary>
    /// Deletes audit entries older than <paramref name="cutoff"/> that belong to the specified
    /// organization (or, when <paramref name="organizationId"/> is null, entries with no
    /// organization). Returns the number of entries deleted.
    /// </summary>
    Task<int> DeleteOlderThanForOrgAsync(Guid? organizationId, DateTime cutoff, CancellationToken ct = default);
}
