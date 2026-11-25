using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Exceptions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// Exposes server-side full-text Content_Search across a single workspace's files
/// (Requirement 6). Delegates to <see cref="IContentSearchService"/> (backed by
/// ripgrep), confining the search to the workspace's resolved directory.
/// </summary>
[ApiController]
[Route("api/v1/workspaces/{workspaceId}/code")]
[Authorize(Policy = "OperatorOrAdmin")]
public class ContentSearchController : ControllerBase
{
    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly IContentSearchService _searchService;
    private readonly IWorkspacePathResolver _pathResolver;
    private readonly ILogger<ContentSearchController> _logger;

    public ContentSearchController(
        IWorkspaceRepository workspaceRepo,
        IContentSearchService searchService,
        IWorkspacePathResolver pathResolver,
        ILogger<ContentSearchController> logger)
    {
        _workspaceRepo = workspaceRepo;
        _searchService = searchService;
        _pathResolver = pathResolver;
        _logger = logger;
    }

    /// <summary>
    /// GET /api/v1/workspaces/{workspaceId}/code/search?q=&amp;max=
    /// Searches file contents within the workspace and returns matches as
    /// <c>{ path, line, column, preview }[]</c>.
    /// </summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search(
        Guid workspaceId,
        [FromQuery(Name = "q")] string? q,
        [FromQuery(Name = "max")] int max,
        CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null) return NotFound();

        // Empty query yields no results (avoids matching every line).
        if (string.IsNullOrEmpty(q))
            return Ok(Array.Empty<object>());

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);
        if (!Directory.Exists(dir))
            return Ok(Array.Empty<object>());

        try
        {
            var matches = await _searchService.SearchAsync(dir, q, max, ct);
            var results = matches.Select(m => new
            {
                path = m.Path,
                line = m.Line,
                column = m.Column,
                preview = m.Preview
            });
            return Ok(results);
        }
        catch (SearchUnavailableException ex)
        {
            _logger.LogWarning(ex, "Content search unavailable for workspace {WorkspaceId}", workspaceId);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "search-unavailable" });
        }
        catch (ContentSearchException ex)
        {
            _logger.LogError(ex, "Content search failed for workspace {WorkspaceId}", workspaceId);
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = ex.Message });
        }
    }
}
