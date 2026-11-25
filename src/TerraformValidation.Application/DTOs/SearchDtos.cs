using TerraformValidation.Domain.Models;

namespace TerraformValidation.Application.DTOs;

public record SearchQuery(
    SearchFilters? Filters,
    TextSearch? TextSearch,
    Pagination Pagination,
    SortSpec? SortBy,
    string? Query = null);

public record SearchFilters(
    List<string>? Environments,
    List<string>? Statuses,
    string? InitiatedBy,
    DateRange? DateRange,
    Guid? WorkspaceId = null);

public record TextSearch(string Field, string Value);

public record Pagination(int Page, int PageSize);

public record SortSpec(string Field, string Direction);

public record SearchResult<T>(List<T> Items, int Total, int Page, int PageSize);
