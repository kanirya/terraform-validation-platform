using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

/// <summary>
/// Repository over the <see cref="DesignVersion"/> entity. Versions are append-only
/// snapshots of a Design captured on manual/named save, autosave, and restore. Reads
/// are keyed by design and returned newest-first (reverse-chronological). (Requirements
/// 14.1–14.6)
/// </summary>
public interface IDesignVersionRepository
{
    /// <summary>Persists a new version snapshot and returns the stored entity.</summary>
    Task<DesignVersion> AddAsync(DesignVersion version, CancellationToken ct = default);

    /// <summary>Returns a single version by id, or <c>null</c> when it does not exist.</summary>
    Task<DesignVersion?> GetByIdAsync(Guid versionId, CancellationToken ct = default);

    /// <summary>
    /// Returns the most recently captured version for a design (by capture time), or
    /// <c>null</c> when the design has no versions yet.
    /// </summary>
    Task<DesignVersion?> GetLatestAsync(Guid designId, CancellationToken ct = default);

    /// <summary>
    /// Returns every version for a design ordered strictly from newest to oldest by
    /// capture time (reverse-chronological). (Requirement 14.4)
    /// </summary>
    Task<List<DesignVersion>> GetHistoryAsync(Guid designId, CancellationToken ct = default);
}
