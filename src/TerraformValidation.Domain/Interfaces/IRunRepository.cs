using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Domain.Interfaces;

public interface IRunRepository
{
    Task<Run> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Run?> FindByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<Run>> ListAsync(RunFilters filters, CancellationToken ct = default);

    /// <summary>
    /// Lists runs without tracking. When <paramref name="workspaceIds"/> is not null only runs of those
    /// workspaces are returned (tenant scoping in cloud mode).
    /// </summary>
    async Task<List<Run>> ListAsync(RunFilters filters, IReadOnlyCollection<Guid>? workspaceIds, CancellationToken ct = default)
    {
        // Default for simple implementations (test fakes); RunRepository filters in the database.
        var runs = await ListAsync(filters, ct);
        return workspaceIds is null
            ? runs
            : runs.Where(r => r.WorkspaceId is { } id && workspaceIds.Contains(id)).ToList();
    }

    /// <summary>
    /// Returns the most recently created run for the given workspace, or null when the workspace
    /// has no runs. Used to determine development workspace idleness for auto-cleanup.
    /// </summary>
    Task<Run?> GetLatestByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default);

    Task<Run> AddAsync(Run run, CancellationToken ct = default);
    Task UpdateAsync(Run run, CancellationToken ct = default);
}
