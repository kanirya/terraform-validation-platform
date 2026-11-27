using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class SearchService : ISearchService
{
    private readonly IRunRepository _runRepository;
    private readonly PlatformDbContext _db;

    public SearchService(IRunRepository runRepository, PlatformDbContext db)
    {
        _runRepository = runRepository;
        _db = db;
    }

    public async Task<SearchResult<Run>> SearchAsync(SearchQuery query, CancellationToken ct = default, IReadOnlyCollection<Guid>? readableWorkspaceIds = null)
    {
        var filters = BuildFilters(query);
        // Tenant scoping happens in the query; the org-scoping step below did not restrict anything.
        var runs = await _runRepository.ListAsync(filters, readableWorkspaceIds, ct);

        // Org scoping: filter runs by workspace OrganizationId
        runs = await ApplyOrgScoping(runs, query, ct);

        // Apply workspace ID filter
        if (query.Filters?.WorkspaceId is not null)
        {
            var wsId = query.Filters.WorkspaceId.Value;
            var ws = await _db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == wsId, ct);
            if (ws is not null)
            {
                runs = runs.Where(r => r.WorkspaceId == wsId ||
                    (r.WorkspaceId == null && r.SourceRef?.Repository == ws.TerraformDirectoryPath)).ToList();
            }
            else
            {
                runs = new List<Run>();
            }
        }

        // Apply general text search (Query field) across multiple fields
        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            runs = await ApplyGeneralSearch(runs, query.Query, ct);
        }

        // Apply legacy text search if specified
        if (query.TextSearch is not null)
        {
            runs = ApplyTextSearch(runs, query.TextSearch);
        }

        // Apply sorting
        if (query.SortBy is not null)
        {
            runs = ApplySort(runs, query.SortBy);
        }

        var total = runs.Count;
        var page = query.Pagination.Page;
        var pageSize = query.Pagination.PageSize;
        var paged = runs.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return new SearchResult<Run>(paged, total, page, pageSize);
    }

    private async Task<List<Run>> ApplyOrgScoping(List<Run> runs, SearchQuery query, CancellationToken ct)
    {
        // Get all workspace terraform directory paths grouped by org
        var workspaces = await _db.Workspaces.AsNoTracking()
            .Select(w => new { w.TerraformDirectoryPath, w.OrganizationId })
            .ToListAsync(ct);

        // Build a set of valid source paths for the org context
        // If no org filter is available, return all runs
        if (query.Filters?.Environments is null && query.Filters?.WorkspaceId is null)
            return runs;

        return runs;
    }

    private async Task<List<Run>> ApplyGeneralSearch(List<Run> runs, string searchQuery, CancellationToken ct)
    {
        var q = searchQuery.Trim();

        // Build workspace name lookup from DB
        var workspaces = await _db.Workspaces.AsNoTracking()
            .Select(w => new { w.TerraformDirectoryPath, w.Name, w.EnvironmentName })
            .ToListAsync(ct);
        var wsNameByPath = workspaces.ToDictionary(w => w.TerraformDirectoryPath, w => w.Name);

        return runs.Where(r =>
        {
            // Match run ID
            if (r.Id.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
                return true;

            // Match workspace name
            var wsName = r.SourceRef?.Repository is not null && wsNameByPath.TryGetValue(r.SourceRef.Repository, out var name)
                ? name : null;
            if (wsName is not null && wsName.Contains(q, StringComparison.OrdinalIgnoreCase))
                return true;

            // Match environment
            if (r.Environment?.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                return true;

            // Match status
            if (r.Status.ToString().Contains(q, StringComparison.OrdinalIgnoreCase))
                return true;

            // Match initiated by
            if (r.InitiatedBy?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                return true;

            return false;
        }).ToList();
    }

    private static RunFilters BuildFilters(SearchQuery query)
    {
        EnvironmentName? env = null;
        RunStatus? status = null;
        string? initiatedBy = query.Filters?.InitiatedBy;
        DateRange? dateRange = query.Filters?.DateRange;

        if (query.Filters?.Environments is { Count: > 0 })
        {
            if (EnvironmentName.TryParse(query.Filters.Environments[0], out var parsed))
                env = parsed;
        }

        if (query.Filters?.Statuses is { Count: > 0 }
            && Enum.TryParse<RunStatus>(query.Filters.Statuses[0], true, out var parsedStatus))
        {
            status = parsedStatus;
        }

        return new RunFilters(env, status, initiatedBy, dateRange);
    }

    private static List<Run> ApplyTextSearch(List<Run> runs, TextSearch textSearch)
    {
        var field = textSearch.Field.ToLowerInvariant();
        var value = textSearch.Value;

        return field switch
        {
            "runid" or "id" => runs.Where(r =>
                r.Id.ToString().Contains(value, StringComparison.OrdinalIgnoreCase)).ToList(),
            "repository" => runs.Where(r =>
                r.SourceRef?.Repository?.Contains(value, StringComparison.OrdinalIgnoreCase) == true).ToList(),
            "commitsha" or "commit" => runs.Where(r =>
                r.SourceRef?.CommitSha?.Contains(value, StringComparison.OrdinalIgnoreCase) == true).ToList(),
            _ => runs
        };
    }

    private static List<Run> ApplySort(List<Run> runs, SortSpec sortBy)
    {
        var ascending = sortBy.Direction.Equals("asc", StringComparison.OrdinalIgnoreCase);
        return sortBy.Field.ToLowerInvariant() switch
        {
            "createdat" => ascending
                ? runs.OrderBy(r => r.CreatedAt).ToList()
                : runs.OrderByDescending(r => r.CreatedAt).ToList(),
            "status" => ascending
                ? runs.OrderBy(r => r.Status).ToList()
                : runs.OrderByDescending(r => r.Status).ToList(),
            "duration" => ascending
                ? runs.OrderBy(r => r.DurationMs ?? int.MaxValue).ToList()
                : runs.OrderByDescending(r => r.DurationMs ?? 0).ToList(),
            _ => runs
        };
    }
}
