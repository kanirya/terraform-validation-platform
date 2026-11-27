using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Agent;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Persistence.Repositories;

namespace TerraformValidation.UnitTests.Agent;

/// <summary><c>GET /api/v1/agent/status?workspaceId=</c> reports the model for that workspace's company.</summary>
public class AgentStatusTests
{
    private static readonly Guid OrgA = Guid.NewGuid();

    private static Guid SeedWorkspace(AgentHarness h, Guid? organizationId)
    {
        using var scope = h.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var id = Guid.NewGuid();
        db.Workspaces.Add(new WorkspaceEntity
        {
            Id = id,
            Name = "company-a",
            OrganizationId = organizationId,
            TerraformDirectoryPath = h.SourceDir,
            TfvarsFilePath = Path.Combine(h.SourceDir, "terraform.tfvars"),
            EnvironmentName = "dev",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        db.SaveChanges();
        return id;
    }

    private static async Task<IActionResult> GetStatusAsync(AgentHarness h, string deploymentMode, ClaimsPrincipal user, Guid workspaceId)
    {
        using var scope = h.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<PlatformDbContext>();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Platform:DeploymentMode"] = deploymentMode })
            .Build();
        var controller = new AgentController(
            h.Runner,
            h.Watcher,
            sp.GetRequiredService<AgentEndpointResolver>(),
            sp.GetRequiredService<AgentToolbox>(),
            new WorkspaceRepository(db),
            new WorkspaceAccessService(db, new WorkspacePermissionResolver(new PermissionService(db), db), config),
            Options.Create(h.Config),
            Options.Create(h.Flags))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } },
        };
        return await controller.GetStatus(workspaceId, default);
    }

    private static string? Source(IActionResult result)
    {
        var ok = Assert.IsType<OkObjectResult>(result);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value));
        return json.RootElement.GetProperty("source").GetString();
    }

    private static ClaimsPrincipal LocalUser() =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "local") }, WorkspaceAccessService.LocalAuthenticationType));

    [Fact]
    public async Task Status_ForACompanysWorkspace_ReportsTheCompanyKey()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "openai")] = "key-a";
        using var h = new AgentHarness(modelConfigured: false, vault: vault);
        var workspace = SeedWorkspace(h, OrgA);

        var result = await GetStatusAsync(h, "local", LocalUser(), workspace);

        Assert.Equal(AgentEndpointResolver.CompanyKeySource, Source(result));
    }

    [Fact]
    public async Task Status_InLocalMode_UsesTheLocalOrganizationsKey_ForAWorkspaceWithoutAnOrganization()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(AgentEndpointResolver.LocalOrganizationId, "claude")] = "local-key";
        using var h = new AgentHarness(modelConfigured: false, vault: vault, localOrganizationId: AgentEndpointResolver.LocalOrganizationId);

        var result = await GetStatusAsync(h, "local", LocalUser(), h.WorkspaceId);

        Assert.Equal(AgentEndpointResolver.CompanyKeySource, Source(result));
    }

    [Fact]
    public async Task Status_ForAWorkspaceTheCallerCannotRead_IsNotFound()
    {
        var vault = new FakeKeyVault();
        vault.OrgKeys[(OrgA, "openai")] = "key-a";
        using var h = new AgentHarness(modelConfigured: false, vault: vault);
        var workspace = SeedWorkspace(h, OrgA);
        var outsider = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim("org_id", Guid.NewGuid().ToString()) }, "Test"));

        var result = await GetStatusAsync(h, "cloud", outsider, workspace);

        var notFound = Assert.IsType<ObjectResult>(result);
        Assert.Equal(404, notFound.StatusCode);
        Assert.Empty(vault.OrgLookups);
    }
}
