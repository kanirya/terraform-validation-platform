using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.IntegrationTests;

/// <summary>
/// Tests for <see cref="ModuleRegistryController"/> (Module Registry API).
/// Requirements: 15.1 (list/search + pagination), 15.2 (create), 15.3 (publish version),
/// 15.4 (download), 15.5 (detail), 15.6 (admin-only delete), 15.7 (401 unauthenticated),
/// 15.8 (403 non-admin delete).
/// </summary>
public class ModuleRegistryControllerTests
{
    private static readonly Guid OrgId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static ModuleRegistryController BuildController(FakeModuleRegistryService svc, bool withOrg = true)
    {
        var httpContext = new DefaultHttpContext();
        if (withOrg) httpContext.Items["OrgId"] = OrgId.ToString();

        return new ModuleRegistryController(svc)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static IFormFile BuildFormFile(byte[] content, string fileName = "module.tar.gz")
    {
        var stream = new MemoryStream(content);
        return new FormFile(stream, 0, content.Length, "file", fileName);
    }

    // ---- 15.1: list with pagination and search ----

    [Fact]
    public async Task Search_ReturnsOk_WithResults()
    {
        var expected = new ModuleSearchResult(new List<ModuleSummary>(), 0, 1, 20);
        var svc = new FakeModuleRegistryService { SearchResult = expected };
        var controller = BuildController(svc);

        var result = await controller.Search("vpc", page: 1, pageSize: 20);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(expected, ok.Value);
        Assert.Equal(OrgId, svc.LastSearchOrgId);
        Assert.Equal("vpc", svc.LastSearchQuery);
    }

    [Fact]
    public async Task Search_ComputesOffsetFromPage()
    {
        var svc = new FakeModuleRegistryService
        {
            SearchResult = new ModuleSearchResult(new List<ModuleSummary>(), 0, 3, 20)
        };
        var controller = BuildController(svc);

        await controller.Search(query: null, page: 3, pageSize: 20);

        Assert.Equal(40, svc.LastSearchOffset); // (3 - 1) * 20
        Assert.Equal(20, svc.LastSearchLimit);
    }

    [Fact]
    public async Task Search_ReturnsBadRequest_WhenNoOrgContext()
    {
        var svc = new FakeModuleRegistryService();
        var controller = BuildController(svc, withOrg: false);

        var result = await controller.Search(null);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- 15.2: create module ----

    [Fact]
    public async Task Create_ReturnsOk_WithCreatedModule()
    {
        var module = new RegistryModule { Id = Guid.NewGuid(), Name = "network", Provider = "aws" };
        var svc = new FakeModuleRegistryService { CreateResult = module };
        var controller = BuildController(svc);

        var result = await controller.Create(new CreateModuleRequest("network", "aws", "networking", "acme"), default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(module, ok.Value);
        Assert.Equal(OrgId, svc.LastCreateOrgId);
        Assert.Equal("acme", svc.LastCreateNamespace);
    }

    [Fact]
    public async Task Create_DefaultsNamespaceToEmpty_WhenNull()
    {
        var svc = new FakeModuleRegistryService { CreateResult = new RegistryModule() };
        var controller = BuildController(svc);

        await controller.Create(new CreateModuleRequest("network", "aws", null), default);

        Assert.Equal(string.Empty, svc.LastCreateNamespace);
    }

    [Fact]
    public async Task Create_ReturnsBadRequest_OnInvalidOperation()
    {
        var svc = new FakeModuleRegistryService { CreateException = new InvalidOperationException("duplicate name") };
        var controller = BuildController(svc);

        var result = await controller.Create(new CreateModuleRequest("network", "aws", null), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Create_ReturnsBadRequest_WhenNoOrgContext()
    {
        var svc = new FakeModuleRegistryService();
        var controller = BuildController(svc, withOrg: false);

        var result = await controller.Create(new CreateModuleRequest("network", "aws", null), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- 15.3: publish version (tar.gz upload) ----

    [Fact]
    public async Task PublishVersion_ReturnsOk_OnSuccess()
    {
        var version = new RegistryModuleVersion { Id = Guid.NewGuid(), Version = "1.0.0" };
        var svc = new FakeModuleRegistryService { PublishResult = version };
        var controller = BuildController(svc);
        var file = BuildFormFile(Encoding.UTF8.GetBytes("fake-tar-gz-bytes"));

        var result = await controller.PublishVersion(Guid.NewGuid(), file, "1.0.0", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(version, ok.Value);
        Assert.Equal("1.0.0", svc.LastPublishVersion);
    }

    [Fact]
    public async Task PublishVersion_ReturnsBadRequest_WhenFileMissing()
    {
        var svc = new FakeModuleRegistryService();
        var controller = BuildController(svc);

        var result = await controller.PublishVersion(Guid.NewGuid(), null!, "1.0.0", default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PublishVersion_ReturnsBadRequest_WhenFileEmpty()
    {
        var svc = new FakeModuleRegistryService();
        var controller = BuildController(svc);
        var file = BuildFormFile(Array.Empty<byte>());

        var result = await controller.PublishVersion(Guid.NewGuid(), file, "1.0.0", default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PublishVersion_ReturnsNotFound_WhenModuleMissing()
    {
        var svc = new FakeModuleRegistryService { PublishException = new KeyNotFoundException("no module") };
        var controller = BuildController(svc);
        var file = BuildFormFile(Encoding.UTF8.GetBytes("data"));

        var result = await controller.PublishVersion(Guid.NewGuid(), file, "1.0.0", default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task PublishVersion_ReturnsBadRequest_OnInvalidOperation()
    {
        // e.g. duplicate version (409-ish), invalid semver, or archive too large
        var svc = new FakeModuleRegistryService { PublishException = new InvalidOperationException("duplicate version") };
        var controller = BuildController(svc);
        var file = BuildFormFile(Encoding.UTF8.GetBytes("data"));

        var result = await controller.PublishVersion(Guid.NewGuid(), file, "1.0.0", default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- 15.4: download archive ----

    [Fact]
    public async Task DownloadVersion_ReturnsFile_OnSuccess()
    {
        var payload = Encoding.UTF8.GetBytes("archive-bytes");
        var svc = new FakeModuleRegistryService { DownloadResult = new MemoryStream(payload) };
        var controller = BuildController(svc);

        var result = await controller.DownloadVersion(Guid.NewGuid(), "1.2.3", default);

        var file = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("application/octet-stream", file.ContentType);
    }

    [Fact]
    public async Task DownloadVersion_ReturnsNotFound_WhenMissing()
    {
        var svc = new FakeModuleRegistryService { DownloadException = new KeyNotFoundException("missing") };
        var controller = BuildController(svc);

        var result = await controller.DownloadVersion(Guid.NewGuid(), "9.9.9", default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // ---- 15.5: module detail with versions ----

    [Fact]
    public async Task GetDetail_ReturnsOk_WhenFound()
    {
        var module = new RegistryModule { Id = Guid.NewGuid(), Name = "network" };
        var svc = new FakeModuleRegistryService { DetailResult = module };
        var controller = BuildController(svc);

        var result = await controller.GetDetail(module.Id, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Same(module, ok.Value);
    }

    [Fact]
    public async Task GetDetail_ReturnsNotFound_WhenNull()
    {
        var svc = new FakeModuleRegistryService { DetailResult = null };
        var controller = BuildController(svc);

        var result = await controller.GetDetail(Guid.NewGuid(), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task GetDetail_ReturnsNotFound_OnKeyNotFound()
    {
        var svc = new FakeModuleRegistryService { DetailException = new KeyNotFoundException("missing") };
        var controller = BuildController(svc);

        var result = await controller.GetDetail(Guid.NewGuid(), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // ---- 15.6: admin-only delete ----

    [Fact]
    public async Task DeleteVersion_ReturnsOk_OnSuccess()
    {
        var svc = new FakeModuleRegistryService();
        var controller = BuildController(svc);

        var result = await controller.DeleteVersion(Guid.NewGuid(), "1.0.0", default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal("1.0.0", svc.LastDeleteVersion);
    }

    [Fact]
    public async Task DeleteVersion_ReturnsNotFound_WhenMissing()
    {
        var svc = new FakeModuleRegistryService { DeleteException = new KeyNotFoundException("missing") };
        var controller = BuildController(svc);

        var result = await controller.DeleteVersion(Guid.NewGuid(), "1.0.0", default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // ---- 15.7 / 15.8: authorization policy enforcement (attribute-level) ----

    [Fact]
    public void Controller_RequiresAuthentication_ForAllEndpoints()
    {
        // 15.7: unauthenticated requests get 401 — enforced by class-level [Authorize].
        var authorize = typeof(ModuleRegistryController)
            .GetCustomAttribute<AuthorizeAttribute>(inherit: true);

        Assert.NotNull(authorize);
    }

    [Fact]
    public void DeleteVersion_RequiresAdminOnlyPolicy()
    {
        // 15.8: non-admin delete gets 403 — enforced by AdminOnly policy on the delete action.
        var method = typeof(ModuleRegistryController).GetMethod(nameof(ModuleRegistryController.DeleteVersion))!;
        var authorize = method.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(authorize);
        Assert.Equal("AdminOnly", authorize!.Policy);
    }

    [Theory]
    [InlineData(nameof(ModuleRegistryController.Create), "OperatorOrAdmin")]
    [InlineData(nameof(ModuleRegistryController.PublishVersion), "OperatorOrAdmin")]
    [InlineData(nameof(ModuleRegistryController.Search), "ViewerOrAbove")]
    [InlineData(nameof(ModuleRegistryController.GetDetail), "ViewerOrAbove")]
    [InlineData(nameof(ModuleRegistryController.DownloadVersion), "ViewerOrAbove")]
    public void Endpoints_EnforceExpectedPolicies(string methodName, string expectedPolicy)
    {
        var method = typeof(ModuleRegistryController).GetMethod(methodName)!;
        var authorize = method.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(authorize);
        Assert.Equal(expectedPolicy, authorize!.Policy);
    }

    // ---- fake service ----

    private sealed class FakeModuleRegistryService : IModuleRegistryService
    {
        public ModuleSearchResult SearchResult { get; set; } = new(new List<ModuleSummary>(), 0, 1, 20);
        public RegistryModule CreateResult { get; set; } = new();
        public RegistryModuleVersion PublishResult { get; set; } = new();
        public Stream DownloadResult { get; set; } = new MemoryStream();
        public RegistryModule? DetailResult { get; set; } = new();

        public InvalidOperationException? CreateException { get; set; }
        public Exception? PublishException { get; set; }
        public Exception? DownloadException { get; set; }
        public Exception? DetailException { get; set; }
        public Exception? DeleteException { get; set; }

        public Guid LastSearchOrgId { get; private set; }
        public string? LastSearchQuery { get; private set; }
        public int LastSearchOffset { get; private set; }
        public int LastSearchLimit { get; private set; }
        public Guid LastCreateOrgId { get; private set; }
        public string? LastCreateNamespace { get; private set; }
        public string? LastPublishVersion { get; private set; }
        public string? LastDeleteVersion { get; private set; }

        public Task<RegistryModule> CreateModuleAsync(Guid orgId, string name, string @namespace, string provider, string? description, CancellationToken ct = default)
        {
            LastCreateOrgId = orgId;
            LastCreateNamespace = @namespace;
            if (CreateException is not null) throw CreateException;
            return Task.FromResult(CreateResult);
        }

        public Task<RegistryModuleVersion> PublishVersionAsync(Guid moduleId, string version, Stream archive, CancellationToken ct = default)
        {
            LastPublishVersion = version;
            if (PublishException is not null) throw PublishException;
            return Task.FromResult(PublishResult);
        }

        public Task<Stream> DownloadVersionAsync(Guid moduleId, string version, CancellationToken ct = default)
        {
            if (DownloadException is not null) throw DownloadException;
            return Task.FromResult(DownloadResult);
        }

        public Task<ModuleSearchResult> SearchAsync(Guid orgId, string? query, int offset, int limit, CancellationToken ct = default)
        {
            LastSearchOrgId = orgId;
            LastSearchQuery = query;
            LastSearchOffset = offset;
            LastSearchLimit = limit;
            return Task.FromResult(SearchResult);
        }

        public Task<RegistryModule> GetDetailAsync(Guid moduleId, CancellationToken ct = default)
        {
            if (DetailException is not null) throw DetailException;
            return Task.FromResult(DetailResult!);
        }

        public Task DeleteVersionAsync(Guid moduleId, string version, CancellationToken ct = default)
        {
            LastDeleteVersion = version;
            if (DeleteException is not null) throw DeleteException;
            return Task.CompletedTask;
        }

        public string GenerateSourceReference(RegistryModule module) =>
            $"source = \"app.example.com/{module.OrganizationId}/{module.Name}/{module.Provider}\"";
    }
}
