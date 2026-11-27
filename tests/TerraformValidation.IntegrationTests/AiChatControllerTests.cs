using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Api.Controllers;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.IntegrationTests;

/// <summary>
/// Unit tests for <see cref="AiChatController"/> covering the AI Chat API contract
/// (Requirement 28): chat with model selection, model listing, preferences,
/// conversation history, the 400-on-missing-key rule, and SSE streaming.
///
/// Uses hand-written fakes (no mocking framework) in keeping with the repo's test style.
/// </summary>
public class AiChatControllerTests
{
    private static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OrgId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid WorkspaceId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ---- Test doubles -----------------------------------------------------

    private sealed class FakeChatService : IAiChatService
    {
        public ModelChatResponse Response = new("Hello from AI", "claude", 42);
        public List<ModelProviderInfo> Models = new();
        public List<ConversationMessageDto> History = new();

        public Guid? LastPreferenceWorkspaceId;
        public string? LastPreferenceProvider;
        public bool PreferenceCalled;
        public bool ClearCalled;
        public string? LastChatProvider;

        public Task<ModelChatResponse> ChatAsync(Guid userId, Guid workspaceId, string message, string? providerId, CancellationToken ct = default)
        {
            LastChatProvider = providerId;
            return Task.FromResult(Response);
        }

        public Task<List<ModelProviderInfo>> GetAvailableModelsAsync(Guid userId, Guid orgId, CancellationToken ct = default)
            => Task.FromResult(Models);

        public Task SetPreferenceAsync(Guid userId, Guid? workspaceId, string providerId, CancellationToken ct = default)
        {
            PreferenceCalled = true;
            LastPreferenceWorkspaceId = workspaceId;
            LastPreferenceProvider = providerId;
            return Task.CompletedTask;
        }

        public Task<List<ConversationMessageDto>> GetConversationAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
            => Task.FromResult(History);

        public Task ClearConversationAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
        {
            ClearCalled = true;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeKeyVault : IAiKeyVault
    {
        // Providers that have a configured key.
        public HashSet<string> ConfiguredProviders = new(StringComparer.OrdinalIgnoreCase);
        public bool ValidResult = true;
        public bool DeleteResult = true;
        public List<AiKeyStatus> Statuses = new();
        public List<(Guid? Org, Guid? User, string Provider)> Stored = new();
        public List<(Guid? Org, Guid? User)> ListArgs = new();
        public List<(Guid? Org, Guid? User, string Provider)> Deleted = new();

        public Task<string?> ResolveKeyAsync(Guid userId, Guid orgId, string providerId, CancellationToken ct = default)
            => Task.FromResult(ConfiguredProviders.Contains(providerId) ? "sk-test-key" : null);

        public Task StoreKeyAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<bool> ValidateAndStoreAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default)
        {
            if (ValidResult) Stored.Add((orgId, userId, providerId));
            return Task.FromResult(ValidResult);
        }

        public Task<string?> GetOrganizationKeyAsync(Guid orgId, string providerId, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<string?> GetPersonalKeyAsync(Guid userId, string providerId, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<AiKeyStatus>> ListKeysAsync(Guid? orgId, Guid? userId, CancellationToken ct = default)
        {
            ListArgs.Add((orgId, userId));
            return Task.FromResult<IReadOnlyList<AiKeyStatus>>(Statuses);
        }

        public Task<bool> DeleteKeyAsync(Guid? orgId, Guid? userId, string providerId, CancellationToken ct = default)
        {
            Deleted.Add((orgId, userId, providerId));
            return Task.FromResult(DeleteResult);
        }
    }

    private sealed class FakeAuthorizationService : IAuthorizationService
    {
        public bool Succeed = true;
        public string? LastPolicy;

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
            => Task.FromResult(Succeed ? AuthorizationResult.Success() : AuthorizationResult.Failed());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
        {
            LastPolicy = policyName;
            return Task.FromResult(Succeed ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        }
    }

    private sealed class FakeAuditLogger : IAuditLogger
    {
        public List<AuditEntry> Entries = new();

        public Task LogAsync(AuditEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default)
            => Task.FromResult(Entries.ToList());
    }

    // ---- Helpers ----------------------------------------------------------

    private static AiChatController BuildController(
        FakeChatService chat,
        FakeKeyVault vault,
        bool withUser = true,
        bool withOrg = true,
        string? acceptHeader = null,
        MemoryStream? responseBody = null,
        FakeAuthorizationService? authz = null,
        FakeAuditLogger? audit = null)
    {
        var httpContext = new DefaultHttpContext();

        if (withUser)
        {
            var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, UserId.ToString()) }, "Test");
            httpContext.User = new ClaimsPrincipal(identity);
        }

        if (withOrg)
            httpContext.Items["OrgId"] = OrgId.ToString();

        if (acceptHeader is not null)
            httpContext.Request.Headers["Accept"] = acceptHeader;

        if (responseBody is not null)
            httpContext.Response.Body = responseBody;

        return new AiChatController(chat, vault, authz ?? new FakeAuthorizationService(), null, audit)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    // ---- 28.1: POST /chat -------------------------------------------------

    [Fact]
    public async Task Chat_ReturnsOk_WithResponse()
    {
        var chat = new FakeChatService();
        var controller = BuildController(chat, new FakeKeyVault());

        var result = await controller.Chat(new MultiModelChatRequest(WorkspaceId, "Hi", null), default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = Assert.IsType<ModelChatResponse>(ok.Value);
        Assert.Equal("Hello from AI", response.Content);
    }

    [Fact]
    public async Task Chat_EmptyMessage_ReturnsBadRequest()
    {
        var controller = BuildController(new FakeChatService(), new FakeKeyVault());

        var result = await controller.Chat(new MultiModelChatRequest(WorkspaceId, "   ", null), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Chat_Unauthenticated_ReturnsUnauthorized()
    {
        var controller = BuildController(new FakeChatService(), new FakeKeyVault(), withUser: false);

        var result = await controller.Chat(new MultiModelChatRequest(WorkspaceId, "Hi", null), default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    // ---- 28.6: 400 when the selected provider has no configured key -------

    [Fact]
    public async Task Chat_ProviderWithoutKey_ReturnsBadRequest()
    {
        var vault = new FakeKeyVault(); // no providers configured
        var controller = BuildController(new FakeChatService(), vault);

        var result = await controller.Chat(new MultiModelChatRequest(WorkspaceId, "Hi", "gemini"), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task Chat_ProviderWithKey_ReturnsOk()
    {
        var vault = new FakeKeyVault { ConfiguredProviders = { "gemini" } };
        var chat = new FakeChatService();
        var controller = BuildController(chat, vault);

        var result = await controller.Chat(new MultiModelChatRequest(WorkspaceId, "Hi", "gemini"), default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal("gemini", chat.LastChatProvider);
    }

    [Fact]
    public async Task Chat_NoProviderSpecified_DoesNotRequireKey()
    {
        // When no provider is specified the service resolves it via the preference chain,
        // so the controller must not perform the up-front key check (28.6 only applies to explicit selection).
        var controller = BuildController(new FakeChatService(), new FakeKeyVault());

        var result = await controller.Chat(new MultiModelChatRequest(WorkspaceId, "Hi", null), default);

        Assert.IsType<OkObjectResult>(result);
    }

    // ---- 28.2: GET /models ------------------------------------------------

    [Fact]
    public async Task GetModels_ReturnsAvailableProviders()
    {
        var chat = new FakeChatService
        {
            Models = { new ModelProviderInfo("claude", "Claude", true, null) }
        };
        var controller = BuildController(chat, new FakeKeyVault());

        var result = await controller.GetModels(default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var models = Assert.IsAssignableFrom<List<ModelProviderInfo>>(ok.Value);
        Assert.Single(models);
    }

    [Fact]
    public async Task GetModels_MissingOrg_ReturnsBadRequest()
    {
        var controller = BuildController(new FakeChatService(), new FakeKeyVault(), withOrg: false);

        var result = await controller.GetModels(default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- 28.3: PUT /preferences ------------------------------------------

    [Fact]
    public async Task SetPreference_WorkspaceScope_PassesWorkspaceId()
    {
        var chat = new FakeChatService();
        var controller = BuildController(chat, new FakeKeyVault());

        var result = await controller.SetPreference(
            new AiPreferenceRequest("claude", "workspace", WorkspaceId.ToString()), default);

        Assert.IsType<OkObjectResult>(result);
        Assert.True(chat.PreferenceCalled);
        Assert.Equal(WorkspaceId, chat.LastPreferenceWorkspaceId);
        Assert.Equal("claude", chat.LastPreferenceProvider);
    }

    [Fact]
    public async Task SetPreference_UserScope_PassesNullWorkspace()
    {
        var chat = new FakeChatService();
        var controller = BuildController(chat, new FakeKeyVault());

        var result = await controller.SetPreference(
            new AiPreferenceRequest("claude", "user", null), default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Null(chat.LastPreferenceWorkspaceId);
    }

    [Fact]
    public async Task SetPreference_MissingProvider_ReturnsBadRequest()
    {
        var controller = BuildController(new FakeChatService(), new FakeKeyVault());

        var result = await controller.SetPreference(new AiPreferenceRequest("", "user", null), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    // ---- 28.4: GET /conversations/{workspaceId} --------------------------

    [Fact]
    public async Task GetConversation_ReturnsHistory()
    {
        var chat = new FakeChatService
        {
            History = { new ConversationMessageDto(Guid.NewGuid(), "user", "hi", "claude", DateTime.UtcNow) }
        };
        var controller = BuildController(chat, new FakeKeyVault());

        var result = await controller.GetConversation(WorkspaceId, default);

        var ok = Assert.IsType<OkObjectResult>(result);
        var history = Assert.IsAssignableFrom<List<ConversationMessageDto>>(ok.Value);
        Assert.Single(history);
    }

    // ---- 28.5: DELETE /conversations/{workspaceId} -----------------------

    [Fact]
    public async Task ClearConversation_ClearsAndReturnsOk()
    {
        var chat = new FakeChatService();
        var controller = BuildController(chat, new FakeKeyVault());

        var result = await controller.ClearConversation(WorkspaceId, default);

        Assert.IsType<OkObjectResult>(result);
        Assert.True(chat.ClearCalled);
    }

    // ---- 28.7: SSE streaming when Accept: text/event-stream --------------

    [Fact]
    public async Task Chat_AcceptEventStream_StreamsSse()
    {
        var chat = new FakeChatService { Response = new ModelChatResponse("streamed content", "claude", 7) };
        using var body = new MemoryStream();
        var controller = BuildController(chat, new FakeKeyVault(),
            acceptHeader: "text/event-stream", responseBody: body);

        var result = await controller.Chat(new MultiModelChatRequest(WorkspaceId, "Hi", null), default);

        Assert.IsType<EmptyResult>(result);
        Assert.Equal("text/event-stream", controller.Response.Headers["Content-Type"]);

        var payload = Encoding.UTF8.GetString(body.ToArray());
        Assert.Contains("data:", payload);
        Assert.Contains("event: done", payload);
        Assert.Contains("streamed content", payload);
    }

    [Fact]
    public async Task Chat_AcceptEventStream_ProviderWithoutKey_ReturnsBadRequest()
    {
        // The missing-key check (28.6) runs before streaming begins, so a clean 400 is returned.
        using var body = new MemoryStream();
        var controller = BuildController(new FakeChatService(), new FakeKeyVault(),
            acceptHeader: "text/event-stream", responseBody: body);

        var result = await controller.Chat(new MultiModelChatRequest(WorkspaceId, "Hi", "gemini"), default);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(0, body.Length);
    }

    // ---- Company and personal AI keys: /keys ------------------------------

    private const string SecretKey = "sk-company-secret-value-123";

    [Fact]
    public async Task SaveKey_OrganizationScope_RequiresAdmin()
    {
        var vault = new FakeKeyVault();
        var authz = new FakeAuthorizationService { Succeed = false };
        var controller = BuildController(new FakeChatService(), vault, authz: authz);

        var result = await controller.SaveKey(new AiKeyRequest("openai", SecretKey, "organization"), default);

        Assert.IsType<ForbidResult>(result);
        Assert.Equal("AdminOnly", authz.LastPolicy);
        Assert.Empty(vault.Stored);
    }

    [Fact]
    public async Task SaveKey_OrganizationScope_StoresForTheCallersOrg_AndAuditsWithoutTheKey()
    {
        var vault = new FakeKeyVault();
        var audit = new FakeAuditLogger();
        var controller = BuildController(new FakeChatService(), vault, audit: audit);

        var result = await controller.SaveKey(new AiKeyRequest("openai", SecretKey, "organization"), default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal((OrgId, (Guid?)null, "openai"), Assert.Single(vault.Stored));
        var entry = Assert.Single(audit.Entries);
        Assert.Equal("ai_key.saved", entry.Operation);
        Assert.Equal(new[] { "provider", "scope" }, entry.Details!.Keys.OrderBy(k => k));
        Assert.DoesNotContain(SecretKey, JsonSerializer.Serialize(entry));
    }

    [Fact]
    public async Task SaveKey_OrganizationScope_RejectedKey_IsNotAudited()
    {
        var vault = new FakeKeyVault { ValidResult = false };
        var audit = new FakeAuditLogger();
        var controller = BuildController(new FakeChatService(), vault, audit: audit);

        var result = await controller.SaveKey(new AiKeyRequest("openai", SecretKey, "organization"), default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task SaveKey_PersonalScope_ChecksNoPolicy_AndIsNotAudited()
    {
        var vault = new FakeKeyVault();
        var authz = new FakeAuthorizationService();
        var audit = new FakeAuditLogger();
        var controller = BuildController(new FakeChatService(), vault, authz: authz, audit: audit);

        var result = await controller.SaveKey(new AiKeyRequest("openai", SecretKey, "personal"), default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Null(authz.LastPolicy);
        Assert.Equal(((Guid?)null, (Guid?)UserId, "openai"), Assert.Single(vault.Stored));
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task ListKeys_OrganizationScope_ReturnsMetadataForTheCallersOrg()
    {
        var vault = new FakeKeyVault { Statuses = { new AiKeyStatus("openai", "organization", DateTime.UtcNow) } };
        var controller = BuildController(new FakeChatService(), vault);

        var result = await controller.ListKeys("organization", default);

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal((OrgId, (Guid?)null), Assert.Single(vault.ListArgs));
        var json = JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"providerId\":\"openai\"", json);
        Assert.DoesNotContain(SecretKey, json);
    }

    [Fact]
    public async Task ListKeys_PersonalScope_IsTheDefault()
    {
        var vault = new FakeKeyVault();
        var controller = BuildController(new FakeChatService(), vault);

        Assert.IsType<OkObjectResult>(await controller.ListKeys(null, default));

        Assert.Equal(((Guid?)null, (Guid?)UserId), Assert.Single(vault.ListArgs));
    }

    [Fact]
    public async Task ListKeys_OrganizationScope_WithoutOrg_ReturnsBadRequest()
    {
        var controller = BuildController(new FakeChatService(), new FakeKeyVault(), withOrg: false);

        var result = await controller.ListKeys("organization", default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task DeleteKey_OrganizationScope_RequiresAdmin()
    {
        var vault = new FakeKeyVault();
        var authz = new FakeAuthorizationService { Succeed = false };
        var controller = BuildController(new FakeChatService(), vault, authz: authz);

        var result = await controller.DeleteKey("openai", "organization", default);

        Assert.IsType<ForbidResult>(result);
        Assert.Equal("AdminOnly", authz.LastPolicy);
        Assert.Empty(vault.Deleted);
    }

    [Fact]
    public async Task DeleteKey_OrganizationScope_DeletesTheCallersOrgKey_AndAudits()
    {
        var vault = new FakeKeyVault();
        var audit = new FakeAuditLogger();
        var controller = BuildController(new FakeChatService(), vault, audit: audit);

        var result = await controller.DeleteKey("openai", "organization", default);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal((OrgId, (Guid?)null, "openai"), Assert.Single(vault.Deleted));
        var entry = Assert.Single(audit.Entries);
        Assert.Equal("ai_key.deleted", entry.Operation);
        Assert.Equal(new[] { "provider", "scope" }, entry.Details!.Keys.OrderBy(k => k));
    }

    [Fact]
    public async Task DeleteKey_NothingSaved_ReturnsNoContent_WithoutAudit()
    {
        var vault = new FakeKeyVault { DeleteResult = false };
        var audit = new FakeAuditLogger();
        var controller = BuildController(new FakeChatService(), vault, audit: audit);

        var result = await controller.DeleteKey("gemini", "organization", default);

        Assert.IsType<NoContentResult>(result);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task DeleteKey_PersonalScope_DeletesTheCallersOwnKey()
    {
        var vault = new FakeKeyVault();
        var authz = new FakeAuthorizationService();
        var controller = BuildController(new FakeChatService(), vault, authz: authz);

        var result = await controller.DeleteKey("openai", null, default);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(authz.LastPolicy);
        Assert.Equal(((Guid?)null, (Guid?)UserId, "openai"), Assert.Single(vault.Deleted));
    }
}
