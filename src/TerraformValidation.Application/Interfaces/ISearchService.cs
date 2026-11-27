using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface ISearchService
{
    /// <param name="readableWorkspaceIds">When not null, only runs of these workspaces are searched (tenant scoping).</param>
    Task<SearchResult<Run>> SearchAsync(SearchQuery query, CancellationToken ct = default, IReadOnlyCollection<Guid>? readableWorkspaceIds = null);
}
