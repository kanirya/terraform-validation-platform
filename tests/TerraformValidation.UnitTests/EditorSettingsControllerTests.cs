using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="EditorSettingsController"/> — the per-user editor settings + layout
/// API (Requirements 9.3-9.5, 11.3-11.5). Verifies the user id is resolved from claims and
/// delegated to <see cref="IEditorSettingsService"/>, that GET returns documented defaults when no
/// row exists, that PUT upserts and echoes the persisted values, and that both endpoints are gated
/// by the <c>OperatorOrAdmin</c> authorization policy.
/// </summary>
public class EditorSettingsControllerTests
{
    private static readonly Guid User1 = Guid.NewGuid();

    private static EditorSettingsController NewController(
        FakeEditorSettingsService? service = null,
        Guid? userId = null,
        string claimType = ClaimTypes.NameIdentifier)
    {
        var httpContext = new DefaultHttpContext();
        if (userId is not null)
        {
            var identity = new ClaimsIdentity(new[] { new Claim(claimType, userId.Value.ToString()) }, "test");
            httpContext.User = new ClaimsPrincipal(identity);
        }

        return new EditorSettingsController(service ?? new FakeEditorSettingsService())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    // ---- GET returns documented defaults when the user has no persisted row (Req 9.5, 11.5) ----

    [Fact]
    public async Task Get_ReturnsDefaults_WhenNoRowExists()
    {
        var controller = NewController(new FakeEditorSettingsService(), User1);

        var result = await controller.Get(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<EditorSettingsDto>(ok.Value);
        Assert.Equal(EditorSettingsDefaults.Theme, dto.Theme);
        Assert.Equal(EditorSettingsDefaults.FontSize, dto.FontSize);
        Assert.Equal(EditorSettingsDefaults.TabSize, dto.TabSize);
        Assert.Equal(EditorSettingsDefaults.Keymap, dto.Keymap);
        Assert.Empty(dto.Layout);
    }

    // ---- GET resolves the user id from claims and returns that user's row (Req 11.4, 9.4) ----

    [Fact]
    public async Task Get_ReturnsPersistedValues_ForClaimUser()
    {
        var service = new FakeEditorSettingsService();
        service.Store[User1] = new EditorSettingsDto("light", 18, 4, "vim",
            new Dictionary<string, double> { ["sidebar"] = 260 });
        var controller = NewController(service, User1);

        var result = await controller.Get(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<EditorSettingsDto>(ok.Value);
        Assert.Equal("light", dto.Theme);
        Assert.Equal(18, dto.FontSize);
        Assert.Equal(260d, dto.Layout["sidebar"]);
        Assert.Equal(User1, service.LastGetUserId);
    }

    [Fact]
    public async Task Get_ReadsUserId_FromSubClaimFallback()
    {
        var service = new FakeEditorSettingsService();
        var controller = NewController(service, User1, claimType: "sub");

        await controller.Get(default);

        Assert.Equal(User1, service.LastGetUserId);
    }

    [Fact]
    public async Task Get_ReturnsUnauthorized_WhenNoUserClaim()
    {
        var controller = NewController(new FakeEditorSettingsService());

        var result = await controller.Get(default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    // ---- PUT upserts for the claim user and echoes the persisted values (Req 9.3, 11.3) ----

    [Fact]
    public async Task Put_UpsertsForClaimUser_AndReturnsPersisted()
    {
        var service = new FakeEditorSettingsService();
        var controller = NewController(service, User1);
        var input = new EditorSettingsDto("terraform-dark", 16, 3, "emacs",
            new Dictionary<string, double> { ["panel"] = 120.5 });

        var result = await controller.Put(input, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var dto = Assert.IsType<EditorSettingsDto>(ok.Value);
        Assert.Equal("emacs", dto.Keymap);
        Assert.Equal(120.5d, dto.Layout["panel"]);
        Assert.Equal(User1, service.LastSaveUserId);
        Assert.Equal(input, service.Store[User1]);
    }

    [Fact]
    public async Task Put_ReturnsUnauthorized_WhenNoUserClaim()
    {
        var controller = NewController(new FakeEditorSettingsService());
        var input = new EditorSettingsDto("a", 10, 2, "default", new Dictionary<string, double>());

        var result = await controller.Put(input, default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    // ---- Authorization: both endpoints require OperatorOrAdmin (Req 4.1 model reuse) ----

    [Fact]
    public void Controller_RequiresOperatorOrAdminPolicy()
    {
        var attr = typeof(EditorSettingsController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(attr);
        Assert.Equal("OperatorOrAdmin", attr!.Policy);
    }

    [Fact]
    public void Route_IsPerUser_NotUnderWorkspaces()
    {
        var attr = typeof(EditorSettingsController).GetCustomAttribute<RouteAttribute>();

        Assert.NotNull(attr);
        Assert.Equal("api/v1/editor-settings", attr!.Template);
    }

    // ---- In-memory fake application service ----

    private sealed class FakeEditorSettingsService : IEditorSettingsService
    {
        public Dictionary<Guid, EditorSettingsDto> Store { get; } = new();
        public Guid? LastGetUserId { get; private set; }
        public Guid? LastSaveUserId { get; private set; }

        public Task<EditorSettingsDto> GetSettingsAsync(Guid userId, CancellationToken ct = default)
        {
            LastGetUserId = userId;
            return Task.FromResult(Store.TryGetValue(userId, out var dto)
                ? dto
                : EditorSettingsDefaults.Create());
        }

        public Task<EditorSettingsDto> SaveSettingsAsync(Guid userId, EditorSettingsDto settings, CancellationToken ct = default)
        {
            LastSaveUserId = userId;
            Store[userId] = settings;
            return Task.FromResult(settings);
        }
    }
}
