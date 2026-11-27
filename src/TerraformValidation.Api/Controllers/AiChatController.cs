using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// REST API for the multi-model AI chat (Requirement 28).
///
/// Endpoints:
///   POST   /api/v1/ai/chat                       — send a message with optional model selection (28.1)
///   GET    /api/v1/ai/models                     — available providers with configured/unconfigured status (28.2)
///   PUT    /api/v1/ai/preferences                — save the model preference at user or workspace level (28.3)
///   GET    /api/v1/ai/conversations/{workspaceId}— conversation history for the current user (28.4)
///   DELETE /api/v1/ai/conversations/{workspaceId}— clear conversation history for the current user (28.5)
///
/// When the request specifies a provider without a configured key a 400 is returned (28.6).
/// When the Accept header includes "text/event-stream" the response is streamed via SSE (28.7).
/// </summary>
[ApiController]
[Route("api/v1/ai")]
[Authorize(Policy = "ViewerOrAbove")]
[EnableRateLimiting("ai")]
public class AiChatController : ControllerBase
{
    private static readonly JsonSerializerOptions SseJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    // SSE responses are emitted in fixed-size slices so clients render incrementally (28.7).
    private const int SseChunkSize = 120;

    private readonly IAiChatService _chat;
    private readonly IAiKeyVault _keyVault;
    private readonly IAuthorizationService _authz;
    private readonly TerraformValidation.Infrastructure.Auth.WorkspaceAccessService? _access;

    public AiChatController(IAiChatService chat, IAiKeyVault keyVault, IAuthorizationService authz,
        TerraformValidation.Infrastructure.Auth.WorkspaceAccessService? access = null)
    {
        _chat = chat;
        _keyVault = keyVault;
        _authz = authz;
        _access = access;
    }

    /// <summary>
    /// A workspace id selects the conversation and the organization whose AI keys pay for the call,
    /// so the caller must have access to that workspace.
    /// </summary>
    private async Task<bool> CanUseWorkspaceAsync(Guid workspaceId, CancellationToken ct) =>
        workspaceId == Guid.Empty || _access is null || await _access.CanAccessWorkspaceAsync(User, workspaceId, "read", ct);

    private static IActionResult WorkspaceNotFound() =>
        new NotFoundObjectResult(new { error = new { code = "NOT_FOUND", message = "Workspace not found" } });

    // -----------------------------------------------------------------------
    // POST /api/v1/ai/chat  (28.1, 28.6, 28.7)
    // -----------------------------------------------------------------------

    [HttpPost("chat")]
    public async Task<IActionResult> Chat([FromBody] MultiModelChatRequest req, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (req is null || string.IsNullOrWhiteSpace(req.Message))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'message' field is required" } });

        var workspaceId = req.WorkspaceId ?? Guid.Empty;
        if (!await CanUseWorkspaceAsync(workspaceId, ct)) return WorkspaceNotFound();

        // 28.6: if the caller explicitly selects a provider that has no resolvable key, reject up front.
        if (!string.IsNullOrWhiteSpace(req.Provider))
        {
            TryGetOrgId(out var orgId);
            var key = await _keyVault.ResolveKeyAsync(userId, orgId, req.Provider, ct);
            if (string.IsNullOrEmpty(key))
                return BadRequest(new
                {
                    error = new
                    {
                        code = "MODEL_UNAVAILABLE",
                        message = $"The model provider '{req.Provider}' is not available because no API key is configured."
                    }
                });
        }

        // 28.7: stream via Server-Sent Events when the client asks for it.
        if (AcceptsEventStream())
        {
            await StreamChatAsync(userId, workspaceId, req.Message, req.Provider, ct);
            return new EmptyResult();
        }

        try
        {
            var result = await _chat.ChatAsync(userId, workspaceId, req.Message, req.Provider, ct);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = new { code = "MODEL_UNAVAILABLE", message = ex.Message } });
        }
    }

    // -----------------------------------------------------------------------
    // GET /api/v1/ai/models  (28.2)
    // -----------------------------------------------------------------------

    [HttpGet("models")]
    public async Task<IActionResult> GetModels(CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = new { code = "ORG_REQUIRED", message = "Missing organization context" } });

        var result = await _chat.GetAvailableModelsAsync(userId, orgId, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // PUT /api/v1/ai/preferences  (28.3)
    // -----------------------------------------------------------------------

    [HttpPut("preferences")]
    public async Task<IActionResult> SetPreference([FromBody] AiPreferenceRequest req, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (req is null || string.IsNullOrWhiteSpace(req.Provider))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'provider' field is required" } });

        // Workspace-scoped preference when scope=workspace and a valid workspace id is supplied; otherwise user-level.
        Guid? workspaceId = null;
        if (string.Equals(req.Scope, "workspace", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(req.ScopeId, out var wsId))
        {
            workspaceId = wsId;
        }

        try
        {
            await _chat.SetPreferenceAsync(userId, workspaceId, req.Provider, ct);
            return Ok(new { message = "Preference updated" });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = ex.Message } });
        }
    }

    // -----------------------------------------------------------------------
    // PUT /api/v1/ai/keys — validate an AI provider API key against the provider
    // and store it at organization or personal scope (Req 11.1, 11.4, 11.6).
    //
    // Organization-scoped keys are shared with every member, so writing one
    // requires the OperatorOrAdmin policy. Personal keys are per-user and may be
    // set by any authenticated caller (ViewerOrAbove, inherited from the controller).
    // Returns { valid } indicating whether the provider accepted the key.
    // -----------------------------------------------------------------------

    [HttpPut("keys")]
    public async Task<IActionResult> SaveKey([FromBody] AiKeyRequest req, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (req is null || string.IsNullOrWhiteSpace(req.Provider) || string.IsNullOrWhiteSpace(req.ApiKey))
            return BadRequest(new { error = new { code = "INVALID_REQUEST", message = "'provider' and 'apiKey' fields are required" } });

        var isOrgScope = string.Equals(req.Scope, "organization", StringComparison.OrdinalIgnoreCase);

        if (isOrgScope)
        {
            // Shared, org-wide key: require operator/admin (respects the dev-mode policy bypass).
            var authorized = await _authz.AuthorizeAsync(User, null, "OperatorOrAdmin");
            if (!authorized.Succeeded) return Forbid();

            if (!TryGetOrgId(out var orgId))
                return BadRequest(new { error = new { code = "ORG_REQUIRED", message = "Missing organization context" } });

            var valid = await _keyVault.ValidateAndStoreAsync(orgId, null, req.Provider, req.ApiKey.Trim(), ct);
            return Ok(new { valid });
        }

        var validPersonal = await _keyVault.ValidateAndStoreAsync(null, userId, req.Provider, req.ApiKey.Trim(), ct);
        return Ok(new { valid = validPersonal });
    }

    // -----------------------------------------------------------------------
    // GET /api/v1/ai/conversations/{workspaceId}  (28.4)
    // -----------------------------------------------------------------------

    [HttpGet("conversations/{workspaceId:guid}")]
    public async Task<IActionResult> GetConversation(Guid workspaceId, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        if (!await CanUseWorkspaceAsync(workspaceId, ct)) return WorkspaceNotFound();
        var result = await _chat.GetConversationAsync(userId, workspaceId, ct);
        return Ok(result);
    }

    // -----------------------------------------------------------------------
    // DELETE /api/v1/ai/conversations/{workspaceId}  (28.5)
    // -----------------------------------------------------------------------

    [HttpDelete("conversations/{workspaceId:guid}")]
    public async Task<IActionResult> ClearConversation(Guid workspaceId, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        if (!await CanUseWorkspaceAsync(workspaceId, ct)) return WorkspaceNotFound();
        await _chat.ClearConversationAsync(userId, workspaceId, ct);
        return Ok(new { message = "Conversation cleared" });
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private bool AcceptsEventStream() =>
        Request.Headers.Accept.Any(h => h is not null && h.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Streams the assistant response as Server-Sent Events. The chat service returns the full
    /// response, which is sliced into ordered <c>data:</c> frames followed by a terminal
    /// <c>event: done</c> frame carrying the provider and token metadata (28.7).
    /// </summary>
    private async Task StreamChatAsync(Guid userId, Guid workspaceId, string message, string? providerId, CancellationToken ct)
    {
        Response.Headers["Content-Type"] = "text/event-stream";
        Response.Headers["Cache-Control"] = "no-cache";
        Response.Headers["Connection"] = "keep-alive";

        ModelChatResponse response;
        try
        {
            response = await _chat.ChatAsync(userId, workspaceId, message, providerId, ct);
        }
        catch (Exception ex)
        {
            var error = JsonSerializer.Serialize(new { message = ex.Message }, SseJsonOptions);
            await Response.WriteAsync($"event: error\ndata: {error}\n\n", ct);
            await Response.Body.FlushAsync(ct);
            return;
        }

        foreach (var chunk in SliceContent(response.Content))
        {
            var data = JsonSerializer.Serialize(new { content = chunk, providerId = response.ProviderId }, SseJsonOptions);
            await Response.WriteAsync($"data: {data}\n\n", ct);
            await Response.Body.FlushAsync(ct);
        }

        var done = JsonSerializer.Serialize(
            new { providerId = response.ProviderId, tokensUsed = response.TokensUsed }, SseJsonOptions);
        await Response.WriteAsync($"event: done\ndata: {done}\n\n", ct);
        await Response.Body.FlushAsync(ct);
    }

    private static IEnumerable<string> SliceContent(string content)
    {
        if (string.IsNullOrEmpty(content))
            yield break;

        for (var offset = 0; offset < content.Length; offset += SseChunkSize)
            yield return content.Substring(offset, Math.Min(SseChunkSize, content.Length - offset));
    }

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out userId);

    private bool TryGetOrgId(out Guid orgId) =>
        Guid.TryParse(HttpContext.Items["OrgId"] as string, out orgId);
}

public record MultiModelChatRequest(Guid? WorkspaceId, string Message, string? Provider = null);
public record AiPreferenceRequest(string Provider, string? Scope = null, string? ScopeId = null);
public record AiKeyRequest(string Provider, string ApiKey, string? Scope = null);
