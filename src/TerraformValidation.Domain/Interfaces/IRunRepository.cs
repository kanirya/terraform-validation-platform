using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Domain.Interfaces;

public interface IRunRepository
{
    Task<Run> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Run?> FindByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<Run>> ListAsync(RunFilters filters, CancellationToken ct = default);

    /// <summary>
    /// Returns the most recently created run for the given workspace, or null when the workspace
    /// has no runs. Used to determine development workspace idleness for auto-cleanup.
    /// </summary>
    Task<Run?> GetLatestByWorkspaceAsync(Guid workspaceId, CancellationToken ct = default);

    Task<Run> AddAsync(Run run, CancellationToken ct = default);
    Task UpdateAsync(Run run, CancellationToken ct = default);
}
