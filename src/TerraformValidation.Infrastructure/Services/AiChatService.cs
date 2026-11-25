using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Routes AI chat requests to the appropriate <see cref="IModelProvider"/>, resolves API keys,
/// and manages per-workspace conversation history.
///
/// Model preference resolution chain (Requirements 10.4, 10.5):
///   explicit request → workspace preference → user preference → org-level default → first provider.
/// Requirements: 10.2, 10.3, 10.4, 10.5, 11.5, 11.7, 12.4, 12.5, 12.7
/// </summary>
public class AiChatService : IAiChatService
{
    // Conversation history is capped to avoid unbounded context-window growth.
    private const int MaxHistoryMessages = 50;
    private const int DefaultMaxOutputTokens = 4096;

    private readonly IEnumerable<IModelProvider> _providers;
    private readonly IAiKeyVault _keyVault;
    private readonly IAiModelPreferenceRepository _preferenceRepo;
    private readonly IAiConversationRepository _conversationRepo;
    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly IConfiguration _config;
    private readonly ILogger<AiChatService> _logger;

    public AiChatService(
        IEnumerable<IModelProvider> providers,
        IAiKeyVault keyVault,
        IAiModelPreferenceRepository preferenceRepo,
        IAiConversationRepository conversationRepo,
        IWorkspaceRepository workspaceRepo,
        IConfiguration config,
        ILogger<AiChatService> logger)
    {
        _providers = providers;
        _keyVault = keyVault;
        _preferenceRepo = preferenceRepo;
        _conversationRepo = conversationRepo;
        _workspaceRepo = workspaceRepo;
        _config = config;
        _logger = logger;
    }

    public async Task<ModelChatResponse> ChatAsync(Guid userId, Guid workspaceId, string message, string? providerId, CancellationToken ct = default)
    {
        // Resolve the organization owning the workspace so org-level keys and defaults apply (Req 11.5).
        var orgId = await ResolveOrgIdAsync(workspaceId, ct);

        // Resolve the target provider via the preference chain (Req 10.2, 10.4, 10.5).
        providerId ??= await ResolveProviderIdAsync(userId, workspaceId, ct);
        var provider = _providers.FirstOrDefault(p => p.ProviderId == providerId);
        if (provider is null)
        {
            _logger.LogWarning("Requested AI provider '{ProviderId}' is not registered", providerId);
            return new ModelChatResponse(
                $"The selected model provider '{providerId}' is not available. Try switching to another provider.",
                providerId ?? "unknown", 0);
        }

        // Resolve API key: personal key takes priority over the org-level key (Req 11.5).
        var apiKey = await _keyVault.ResolveKeyAsync(userId, orgId, provider.ProviderId, ct);
        if (string.IsNullOrEmpty(apiKey))
        {
            return new ModelChatResponse(
                $"No API key is configured for {provider.DisplayName}. Configure a key or switch to another provider.",
                provider.ProviderId, 0);
        }

        // Load the full conversation history for this workspace session. Because history is stored
        // per workspace (independent of provider), it carries forward when the provider changes (Req 12.4, 12.5).
        var history = await _conversationRepo.GetHistoryAsync(userId, workspaceId, ct);
        var messages = history.Select(h => new ChatMessage(h.Role, h.Content)).ToList();
        if (messages.Count > MaxHistoryMessages)
            messages = messages.Skip(messages.Count - MaxHistoryMessages).ToList();

        messages.Add(new ChatMessage("user", message));

        // Enforce the configurable max output token limit (default 4096), never exceeding the provider cap (Req 12.7).
        var maxTokens = ResolveMaxTokens(provider);

        ModelChatResponse response;
        try
        {
            response = await provider.SendAsync(new ModelChatRequest(messages, maxTokens), apiKey, ct);
        }
        catch (Exception ex)
        {
            // Surface a descriptive error and suggest an alternative provider (Req 12.6).
            _logger.LogError(ex, "AI provider '{ProviderId}' failed for user {UserId}", provider.ProviderId, userId);
            return new ModelChatResponse(
                $"{provider.DisplayName} returned an error: {ex.Message}. Try switching to an alternative provider.",
                provider.ProviderId, 0);
        }

        // Persist both the user message and assistant response so context is preserved for the session.
        var now = DateTime.UtcNow;
        await _conversationRepo.AddMessageAsync(new AiConversationMessage
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            WorkspaceId = workspaceId,
            Role = "user",
            Content = message,
            ProviderId = provider.ProviderId,
            Timestamp = now
        }, ct);
        await _conversationRepo.AddMessageAsync(new AiConversationMessage
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            WorkspaceId = workspaceId,
            Role = "assistant",
            Content = response.Content,
            ProviderId = provider.ProviderId,
            Timestamp = DateTime.UtcNow
        }, ct);

        return response;
    }

    public async Task<List<ModelProviderInfo>> GetAvailableModelsAsync(Guid userId, Guid orgId, CancellationToken ct = default)
    {
        // Only providers with a resolvable API key (personal or org) are considered available (Req 10.3, 11.7).
        var result = new List<ModelProviderInfo>();
        foreach (var provider in _providers)
        {
            var key = await _keyVault.ResolveKeyAsync(userId, orgId, provider.ProviderId, ct);
            if (string.IsNullOrEmpty(key))
                continue; // Exclude providers without a configured key.

            result.Add(new ModelProviderInfo(provider.ProviderId, provider.DisplayName, true, null));
        }
        return result;
    }

    public async Task SetPreferenceAsync(Guid userId, Guid? workspaceId, string providerId, CancellationToken ct = default)
    {
        var existing = await _preferenceRepo.GetAsync(userId, workspaceId, ct);
        await _preferenceRepo.UpsertAsync(new AiModelPreference
        {
            Id = existing?.Id ?? Guid.NewGuid(),
            UserId = userId,
            WorkspaceId = workspaceId,
            ProviderId = providerId
        }, ct);
    }

    public async Task<List<ConversationMessageDto>> GetConversationAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
    {
        var history = await _conversationRepo.GetHistoryAsync(userId, workspaceId, ct);
        return history
            .Select(m => new ConversationMessageDto(m.Id, m.Role, m.Content, m.ProviderId, m.Timestamp))
            .ToList();
    }

    public Task ClearConversationAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
        => _conversationRepo.ClearHistoryAsync(userId, workspaceId, ct);

    /// <summary>
    /// Resolves the provider id using the preference chain: workspace preference → user preference
    /// → org-level default → first registered provider (Req 10.4, 10.5).
    /// </summary>
    private async Task<string> ResolveProviderIdAsync(Guid userId, Guid workspaceId, CancellationToken ct)
    {
        var workspacePref = await _preferenceRepo.GetAsync(userId, workspaceId, ct);
        if (workspacePref is not null) return workspacePref.ProviderId;

        var userPref = await _preferenceRepo.GetAsync(userId, null, ct);
        if (userPref is not null) return userPref.ProviderId;

        // Org-level default configured by an admin (Req 10.5).
        var orgDefault = _config["Platform:Ai:DefaultProvider"];
        if (!string.IsNullOrWhiteSpace(orgDefault) && _providers.Any(p => p.ProviderId == orgDefault))
            return orgDefault;

        return _providers.First().ProviderId;
    }

    private async Task<Guid> ResolveOrgIdAsync(Guid workspaceId, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        return workspace?.OrganizationId ?? Guid.Empty;
    }

    /// <summary>
    /// Determines the max output tokens for a request: the org-configured limit (default 4096),
    /// clamped to the provider's own maximum (Req 12.7).
    /// </summary>
    private int ResolveMaxTokens(IModelProvider provider)
    {
        var configured = DefaultMaxOutputTokens;
        if (int.TryParse(_config["Platform:Ai:MaxOutputTokens"], out var parsed) && parsed > 0)
            configured = parsed;
        return Math.Min(configured, provider.MaxOutputTokens);
    }
}
