using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Application.Exceptions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="ContentSearchController"/> — the full-text Content_Search
/// endpoint (Requirement 6.1, 6.2). Verifies workspace resolution and 404 for unknown
/// workspaces, the { path, line, column, preview } result shape, empty-query and
/// empty-result 200 responses, and the exception-to-status-code mapping
/// (SearchUnavailableException → 503, ContentSearchException → 500). The mapping is
/// tested with a fake IContentSearchService so it does not depend on ripgrep being
/// installed on the host.
/// </summary>
public class ContentSearchControllerTests
{
    private static ContentSearchController NewController(
        FakeContentSearchService? svc = null,
        FakeWorkspaceRepository? repo = null)
    {
        return new ContentSearchController(
            repo ?? FakeWorkspaceRepository.WithDefaultWorkspace(out _),
            svc ?? new FakeContentSearchService(),
            new PassthroughPathResolver(),
            new Microsoft.Extensions.Logging.Abstractions.NullLogger<ContentSearchController>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static object? GetProp(object obj, string name)
        => obj.GetType().GetProperty(name)?.GetValue(obj);

    [Fact]
    public async Task Search_UnknownWorkspace_ReturnsNotFound()
    {
        var repo = new FakeWorkspaceRepository();
        var controller = NewController(repo: repo);

        var result = await controller.Search(Guid.NewGuid(), "query", 0, default);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Search_ReturnsMatchesWithPathLineColumnPreview()
    {
        var repo = FakeWorkspaceRepository.WithDefaultWorkspace(out var wsId);
        var svc = new FakeContentSearchService
        {
            Matches = new List<SearchMatch>
            {
                new("main.tf", 12, 3, "resource \"aws_s3_bucket\" \"b\" {")
            }
        };
        var controller = NewController(svc: svc, repo: repo);

        var result = await controller.Search(wsId, "aws_s3_bucket", 0, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var items = ((System.Collections.IEnumerable)ok.Value!).Cast<object>().ToList();
        var first = Assert.Single(items);
        Assert.Equal("main.tf", GetProp(first, "path"));
        Assert.Equal(12, GetProp(first, "line"));
        Assert.Equal(3, GetProp(first, "column"));
        Assert.Equal("resource \"aws_s3_bucket\" \"b\" {", GetProp(first, "preview"));
    }

    [Fact]
    public async Task Search_EmptyQuery_ReturnsEmptyArrayWithoutCallingService()
    {
        var repo = FakeWorkspaceRepository.WithDefaultWorkspace(out var wsId);
        var svc = new FakeContentSearchService();
        var controller = NewController(svc: svc, repo: repo);

        var result = await controller.Search(wsId, "", 0, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Empty(((System.Collections.IEnumerable)ok.Value!).Cast<object>());
        Assert.False(svc.WasCalled);
    }

    [Fact]
    public async Task Search_NoMatches_ReturnsEmptyArray()
    {
        var repo = FakeWorkspaceRepository.WithDefaultWorkspace(out var wsId);
        var svc = new FakeContentSearchService { Matches = new List<SearchMatch>() };
        var controller = NewController(svc: svc, repo: repo);

        var result = await controller.Search(wsId, "nomatch", 0, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Empty(((System.Collections.IEnumerable)ok.Value!).Cast<object>());
    }

    [Fact]
    public async Task Search_SearchUnavailable_Returns503WithErrorCode()
    {
        var repo = FakeWorkspaceRepository.WithDefaultWorkspace(out var wsId);
        var svc = new FakeContentSearchService
        {
            ThrowOnSearch = new SearchUnavailableException("rg not installed")
        };
        var controller = NewController(svc: svc, repo: repo);

        var result = await controller.Search(wsId, "query", 0, default);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, obj.StatusCode);
        Assert.Equal("search-unavailable", GetProp(obj.Value!, "error"));
    }

    [Fact]
    public async Task Search_ContentSearchException_Returns500WithErrorSummary()
    {
        var repo = FakeWorkspaceRepository.WithDefaultWorkspace(out var wsId);
        var svc = new FakeContentSearchService
        {
            ThrowOnSearch = new ContentSearchException("ripgrep failed (exit code 2): boom", 2)
        };
        var controller = NewController(svc: svc, repo: repo);

        var result = await controller.Search(wsId, "query", 0, default);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status500InternalServerError, obj.StatusCode);
        Assert.Equal("ripgrep failed (exit code 2): boom", GetProp(obj.Value!, "error"));
    }

    [Fact]
    public void Search_RequiresOperatorOrAdminPolicy()
    {
        var attr = typeof(ContentSearchController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(attr);
        Assert.Equal("OperatorOrAdmin", attr!.Policy);
    }

    // -------------------------------------------------------------------
    // In-memory fakes
    // -------------------------------------------------------------------

    private sealed class FakeContentSearchService : IContentSearchService
    {
        public List<SearchMatch> Matches { get; set; } = new();
        public Exception? ThrowOnSearch { get; set; }
        public bool WasCalled { get; private set; }

        public Task<IReadOnlyList<SearchMatch>> SearchAsync(
            string workspaceDir, string query, int maxResults, CancellationToken ct)
        {
            WasCalled = true;
            if (ThrowOnSearch is not null) throw ThrowOnSearch;
            return Task.FromResult<IReadOnlyList<SearchMatch>>(Matches);
        }
    }

    private sealed class PassthroughPathResolver : IWorkspacePathResolver
    {
        // Return the current directory (which exists) so the controller proceeds to search.
        public string ResolveWorkspaceDirectory(Guid workspaceId, string terraformDirectoryPath)
            => Directory.GetCurrentDirectory();

        public bool TryResolvePath(string workspaceDirectory, string relativePath, out string absolutePath, bool allowWorkspaceRoot = true)
        {
            absolutePath = Path.Combine(workspaceDirectory, relativePath);
            return true;
        }
    }

    private sealed class FakeWorkspaceRepository : IWorkspaceRepository
    {
        private readonly Dictionary<Guid, WorkspaceEntity> _byId = new();

        public static FakeWorkspaceRepository WithDefaultWorkspace(out Guid workspaceId)
        {
            var repo = new FakeWorkspaceRepository();
            workspaceId = Guid.NewGuid();
            repo._byId[workspaceId] = new WorkspaceEntity
            {
                Id = workspaceId,
                Name = "test",
                TerraformDirectoryPath = "."
            };
            return repo;
        }

        public Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_byId.TryGetValue(id, out var w) ? w : null);

        public Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default)
            => Task.FromResult(_byId.Values.ToList());

        public Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default)
        {
            _byId[workspace.Id] = workspace;
            return Task.FromResult(workspace);
        }

        public Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default)
        {
            _byId[workspace.Id] = workspace;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _byId.Remove(id);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default)
            => Task.FromResult(_byId.Values.Any(w => w.Name == name));
    }
}
