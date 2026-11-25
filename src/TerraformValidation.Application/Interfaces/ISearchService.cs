using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

public interface ISearchService
{
    Task<SearchResult<Run>> SearchAsync(SearchQuery query, CancellationToken ct = default);
}
