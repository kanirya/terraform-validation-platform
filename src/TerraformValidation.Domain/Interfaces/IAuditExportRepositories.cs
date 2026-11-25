using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface IExportDestinationRepository
{
    Task<List<ExportDestination>> GetByOrgAsync(Guid orgId, CancellationToken ct = default);
    Task<ExportDestination?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<ExportDestination> AddAsync(ExportDestination destination, CancellationToken ct = default);
    Task UpdateAsync(ExportDestination destination, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public interface IRetentionPolicyRepository
{
    Task<RetentionPolicy?> GetByOrgAsync(Guid orgId, CancellationToken ct = default);
    Task<RetentionPolicy> UpsertAsync(RetentionPolicy policy, CancellationToken ct = default);

    /// <summary>
    /// Returns every configured retention policy. Used by retention cleanup to resolve each
    /// organization's retention period; organizations without a row fall back to the default.
    /// </summary>
    Task<List<RetentionPolicy>> GetAllAsync(CancellationToken ct = default);
}

public interface IAuditExportBatchRepository
{
    Task<List<AuditExportBatch>> GetPendingAsync(CancellationToken ct = default);
    Task<List<AuditExportBatch>> GetFailedAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns the current open (not yet full) pending batch for a destination that still has
    /// room for more events (EventCount &lt; maxSize), or null if none exists. Used to accumulate
    /// events into batches of up to <paramref name="maxSize"/> events.
    /// </summary>
    Task<AuditExportBatch?> GetOpenBatchAsync(Guid destinationId, int maxSize, CancellationToken ct = default);

    Task<AuditExportBatch> AddAsync(AuditExportBatch batch, CancellationToken ct = default);
    Task UpdateAsync(AuditExportBatch batch, CancellationToken ct = default);
}
