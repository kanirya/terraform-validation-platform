using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="SsoController"/> — the SSO Authentication API (Requirement 29).
/// Verifies secret redaction on reads (29.1), configuration create/update (29.2), test connection
/// (29.3), group-mapping CRUD (29.4-29.6), SAML/OIDC callback token issuance (29.7, 29.8), and
/// that configuration-modifying endpoints are gated by the admin-only authorization policy (29.9).
/// </summary>
public class SsoControllerTests
{
    private static readonly Guid Org = Guid.NewGuid();

    private static SsoController NewController(
        FakeSsoService? sso = null,
        FakeSsoConfigService? cfg = null,
        FakeGroupMappingService? groups = null,
        FakeAuthService? auth = null,
        bool withOrg = true)
    {
        var controller = new SsoController(
            sso ?? new FakeSsoService(),
            cfg ?? new FakeSsoConfigService(),
            groups ?? new FakeGroupMappingService(),
            auth ?? new FakeAuthService())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        if (withOrg) controller.HttpContext.Items["OrgId"] = Org.ToString();
        return controller;
    }

    private static object? Prop(object obj, string name) =>
        obj.GetType().GetProperty(name)?.GetValue(obj);

    // ---- GET /configuration — redaction (Req 29.1) ----

    [Fact]
    public async Task GetConfiguration_RedactsSecrets()
    {
        var cfg = new FakeSsoConfigService
        {
            Config = new SsoConfiguration
            {
                Id = Guid.NewGuid(),
                OrganizationId = Org,
                Protocol = "oidc",
                Enabled = true,
                OidcClientId = "client-123",
                OidcClientSecret = "super-secret-value",
                OidcIssuerUrl = "https://idp.example.com",
                SamlCertificate = "MIIC-cert-bytes"
            }
        };
        var controller = NewController(cfg: cfg);

        var result = await controller.GetConfiguration(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = ok.Value!;
        Assert.Equal(SsoConfigurationService.RedactedSecret, Prop(body, "OidcClientSecret"));
        Assert.Equal(SsoConfigurationService.RedactedSecret, Prop(body, "SamlCertificate"));
        // Non-secret fields are preserved.
        Assert.Equal("client-123", Prop(body, "OidcClientId"));
        Assert.Equal("oidc", Prop(body, "Protocol"));
    }

    [Fact]
    public async Task GetConfiguration_RequestsRedactionFromService()
    {
        var cfg = new FakeSsoConfigService { Config = new SsoConfiguration { OrganizationId = Org, Protocol = "oidc" } };
        var controller = NewController(cfg: cfg);

        await controller.GetConfiguration(default);

        Assert.True(cfg.LastRedactSecrets);
    }

    [Fact]
    public async Task GetConfiguration_NotConfigured_ReturnsNotFound()
    {
        var controller = NewController(cfg: new FakeSsoConfigService { Config = null });

        var result = await controller.GetConfiguration(default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public async Task GetConfiguration_MissingOrgContext_ReturnsBadRequest()
    {
        var controller = NewController(withOrg: false);

        var result = await controller.GetConfiguration(default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- PUT /configuration (Req 29.2) ----

    [Fact]
    public async Task UpdateConfiguration_SavesAndReturnsRedacted()
    {
        var cfg = new FakeSsoConfigService();
        var controller = NewController(cfg: cfg);
        var input = new SsoConfiguration
        {
            Protocol = "oidc",
            Enabled = true,
            OidcClientId = "abc",
            OidcClientSecret = "new-secret",
            OidcIssuerUrl = "https://idp.example.com"
        };

        var result = await controller.UpdateConfiguration(input, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(Org, cfg.SavedOrgId);
        Assert.Same(input, cfg.SavedConfig);
        // The persisted secret is never echoed back.
        Assert.Equal(SsoConfigurationService.RedactedSecret, Prop(ok.Value!, "OidcClientSecret"));
    }

    [Fact]
    public async Task UpdateConfiguration_MissingOrgContext_ReturnsBadRequest()
    {
        var controller = NewController(withOrg: false);

        var result = await controller.UpdateConfiguration(new SsoConfiguration { Protocol = "oidc" }, default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- POST /test (Req 29.3) ----

    [Fact]
    public async Task TestConfiguration_ReturnsServiceResult()
    {
        var cfg = new FakeSsoConfigService
        {
            TestResult = new SsoConfigTestResult(true, "OIDC configuration is valid", new List<string> { "Retrieved OpenID discovery document" })
        };
        var controller = NewController(cfg: cfg);

        var result = await controller.TestConfiguration(new SsoConfiguration { Protocol = "oidc" }, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(true, Prop(ok.Value!, "success"));
        Assert.Equal("OIDC configuration is valid", Prop(ok.Value!, "message"));
    }

    [Fact]
    public async Task TestConfiguration_FailedValidation_ReturnsOkWithFailureBody()
    {
        var cfg = new FakeSsoConfigService
        {
            TestResult = new SsoConfigTestResult(false, "OIDC configuration test failed", new List<string> { "Missing OIDC client ID" })
        };
        var controller = NewController(cfg: cfg);

        var result = await controller.TestConfiguration(new SsoConfiguration { Protocol = "oidc" }, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(false, Prop(ok.Value!, "success"));
    }

    // ---- Group mappings (Req 29.4, 29.5, 29.6) ----

    [Fact]
    public async Task GetGroupMappings_ReturnsMappingsForOrg()
    {
        var groups = new FakeGroupMappingService();
        groups.Mappings.Add(new GroupMapping { Id = Guid.NewGuid(), OrganizationId = Org, IdpGroupName = "engineering", TeamId = Guid.NewGuid() });
        var controller = NewController(groups: groups);

        var result = await controller.GetGroupMappings(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var list = Assert.IsType<List<GroupMapping>>(ok.Value);
        Assert.Single(list);
        Assert.Equal(Org, groups.LastGetOrgId);
    }

    [Fact]
    public async Task CreateGroupMapping_CreatesForOrg()
    {
        var groups = new FakeGroupMappingService();
        var controller = NewController(groups: groups);
        var teamId = Guid.NewGuid();

        var result = await controller.CreateGroupMapping(new CreateGroupMappingRequest("engineering", teamId), default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var mapping = Assert.IsType<GroupMapping>(ok.Value);
        Assert.Equal(Org, mapping.OrganizationId);
        Assert.Equal("engineering", mapping.IdpGroupName);
        Assert.Equal(teamId, mapping.TeamId);
    }

    [Fact]
    public async Task DeleteGroupMapping_DeletesById()
    {
        var groups = new FakeGroupMappingService();
        var id = Guid.NewGuid();
        var controller = NewController(groups: groups);

        var result = await controller.DeleteGroupMapping(id, default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(id, groups.LastDeletedId);
    }

    [Fact]
    public async Task DeleteGroupMapping_NotFound_Returns404()
    {
        var groups = new FakeGroupMappingService { ThrowNotFoundOnDelete = true };
        var controller = NewController(groups: groups);

        var result = await controller.DeleteGroupMapping(Guid.NewGuid(), default);

        Assert.IsType<NotFoundObjectResult>(result);
    }

    // ---- SAML callback (Req 29.7) ----

    [Fact]
    public async Task SamlCallback_Success_IssuesTokenAndHidesEntity()
    {
        var user = new AppUser { Id = Guid.NewGuid(), Email = "user@example.com", FullName = "Test User", PasswordHash = "hash" };
        var sso = new FakeSsoService { SamlResult = new SsoAuthResult(true, user, null, null) };
        var controller = NewController(sso: sso, auth: new FakeAuthService { Token = "jwt-token" });

        var result = await controller.SamlCallback("base64-assertion", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal("jwt-token", Prop(ok.Value!, "token"));
        var userObj = Prop(ok.Value!, "user")!;
        Assert.Equal("user@example.com", Prop(userObj, "Email"));
        // The password hash must never be part of the response.
        Assert.Null(userObj.GetType().GetProperty("PasswordHash"));
    }

    [Fact]
    public async Task SamlCallback_Failure_ReturnsUnauthorized()
    {
        var sso = new FakeSsoService { SamlResult = new SsoAuthResult(false, null, "No matching SSO configuration found", null) };
        var controller = NewController(sso: sso);

        var result = await controller.SamlCallback("base64-assertion", default);

        Assert.IsType<UnauthorizedObjectResult>(result);
    }

    [Fact]
    public async Task SamlCallback_MissingResponse_ReturnsBadRequest()
    {
        var controller = NewController();

        var result = await controller.SamlCallback("", default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- OIDC callback (Req 29.8) ----

    [Fact]
    public async Task OidcCallback_Success_IssuesToken()
    {
        var user = new AppUser { Id = Guid.NewGuid(), Email = "u@example.com", FullName = "U", PasswordHash = "hash" };
        var sso = new FakeSsoService { OidcResult = new SsoAuthResult(true, user, null, null) };
        var controller = NewController(sso: sso, auth: new FakeAuthService { Token = "oidc-jwt" });

        var result = await controller.OidcCallback("auth-code", "state-nonce", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal("oidc-jwt", Prop(ok.Value!, "token"));
    }

    [Fact]
    public async Task OidcCallback_MissingParameters_ReturnsBadRequest()
    {
        var controller = NewController();

        Assert.IsType<BadRequestObjectResult>(await controller.OidcCallback("", "state", default));
        Assert.IsType<BadRequestObjectResult>(await controller.OidcCallback("code", "", default));
    }

    [Fact]
    public async Task OidcCallback_InvalidState_ReturnsUnauthorized()
    {
        var sso = new FakeSsoService { OidcResult = new SsoAuthResult(false, null, "Invalid or expired state parameter", null) };
        var controller = NewController(sso: sso);

        var result = await controller.OidcCallback("code", "bad-state", default);

        Assert.IsType<UnauthorizedObjectResult>(result);
    }

    // ---- Admin-only authorization on config-modifying endpoints (Req 29.9) ----

    [Theory]
    [InlineData(nameof(SsoController.GetConfiguration))]
    [InlineData(nameof(SsoController.UpdateConfiguration))]
    [InlineData(nameof(SsoController.TestConfiguration))]
    [InlineData(nameof(SsoController.GetGroupMappings))]
    [InlineData(nameof(SsoController.CreateGroupMapping))]
    [InlineData(nameof(SsoController.DeleteGroupMapping))]
    public void ConfigEndpoints_RequireAdminOnlyPolicy(string methodName)
    {
        var method = typeof(SsoController).GetMethod(methodName)!;
        var attr = method.GetCustomAttribute<AuthorizeAttribute>();

        Assert.NotNull(attr);
        Assert.Equal("AdminOnly", attr!.Policy);
    }

    [Theory]
    [InlineData(nameof(SsoController.SamlCallback))]
    [InlineData(nameof(SsoController.OidcCallback))]
    public void CallbackEndpoints_AllowAnonymous(string methodName)
    {
        var method = typeof(SsoController).GetMethod(methodName)!;

        Assert.NotNull(method.GetCustomAttribute<AllowAnonymousAttribute>());
    }

    // -------------------------------------------------------------------
    // In-memory fakes
    // -------------------------------------------------------------------

    private sealed class FakeSsoConfigService : ISsoConfigurationService
    {
        public SsoConfiguration? Config { get; set; }
        public bool LastRedactSecrets { get; private set; }
        public Guid SavedOrgId { get; private set; }
        public SsoConfiguration? SavedConfig { get; private set; }
        public SsoConfigTestResult TestResult { get; set; } = new(true, "ok", new List<string>());

        public Task<SsoConfiguration?> GetConfigurationAsync(Guid orgId, bool redactSecrets = true, CancellationToken ct = default)
        {
            LastRedactSecrets = redactSecrets;
            return Task.FromResult(Config);
        }

        public Task<SsoConfiguration> SaveConfigurationAsync(Guid orgId, SsoConfiguration config, CancellationToken ct = default)
        {
            SavedOrgId = orgId;
            SavedConfig = config;
            return Task.FromResult(config);
        }

        public Task<SsoConfigTestResult> TestConfigurationAsync(SsoConfiguration config, CancellationToken ct = default)
            => Task.FromResult(TestResult);
    }

    private sealed class FakeGroupMappingService : IGroupMappingService
    {
        public List<GroupMapping> Mappings { get; } = new();
        public Guid LastGetOrgId { get; private set; }
        public Guid LastDeletedId { get; private set; }
        public bool ThrowNotFoundOnDelete { get; set; }

        public Task SynchronizeGroupsAsync(Guid userId, Guid orgId, List<string> idpGroups, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<List<GroupMapping>> GetMappingsAsync(Guid orgId, CancellationToken ct = default)
        {
            LastGetOrgId = orgId;
            return Task.FromResult(Mappings);
        }

        public Task<GroupMapping> CreateMappingAsync(Guid orgId, string idpGroupName, Guid teamId, CancellationToken ct = default)
        {
            var mapping = new GroupMapping { Id = Guid.NewGuid(), OrganizationId = orgId, IdpGroupName = idpGroupName, TeamId = teamId };
            Mappings.Add(mapping);
            return Task.FromResult(mapping);
        }

        public Task DeleteMappingAsync(Guid id, CancellationToken ct = default)
        {
            if (ThrowNotFoundOnDelete) throw new KeyNotFoundException("Mapping not found");
            LastDeletedId = id;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSsoService : ISsoService
    {
        public SsoAuthResult SamlResult { get; set; } = new(false, null, "not set", null);
        public SsoAuthResult OidcResult { get; set; } = new(false, null, "not set", null);

        public Task<string> InitiateSamlLoginAsync(Guid orgId, CancellationToken ct = default) => Task.FromResult("url");
        public Task<SsoAuthResult> ProcessSamlCallbackAsync(string samlResponse, CancellationToken ct = default) => Task.FromResult(SamlResult);
        public Task<string> InitiateOidcLoginAsync(Guid orgId, CancellationToken ct = default) => Task.FromResult("url");
        public Task<SsoAuthResult> ProcessOidcCallbackAsync(string code, string state, CancellationToken ct = default) => Task.FromResult(OidcResult);
        public Task<bool> ValidateConfigAsync(SsoConfiguration config, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakeAuthService : IAuthService
    {
        public string Token { get; set; } = "token";

        public string GenerateToken(AppUser user, string? orgId = null, string? orgRole = null) => Token;

        public Task<AppUser> ProvisionSsoUserAsync(string email, string? firstName, string? lastName, Guid organizationId, string defaultRole, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<(AppUser? user, string? error)> RegisterAsync(string email, string password, string fullName, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<(AppUser? user, string? error)> LoginAsync(string email, string password, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<(Organization? org, AppUser? user, string? error)> CreateOrganizationAsync(string orgName, string slug, string email, string password, string fullName, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<(string token, RefreshToken entity)> GenerateRefreshTokenAsync(Guid userId, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<(AppUser? user, string? newAccessToken, string? newRefreshToken, string? error)> RefreshTokenAsync(string refreshToken, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task RevokeUserTokensAsync(Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<object>> GetUserOrgsAsync(Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
