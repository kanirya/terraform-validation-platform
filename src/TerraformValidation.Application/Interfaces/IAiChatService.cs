namespace TerraformValidation.Application.Interfaces;

public interface IModelProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    int MaxOutputTokens { get; }
    Task<ModelChatResponse> SendAsync(ModelChatRequest request, string apiKey, CancellationToken ct = default);
    Task<bool> ValidateKeyAsync(string apiKey, CancellationToken ct = default);
}

public interface IAiChatService
{
    Task<ModelChatResponse> ChatAsync(Guid userId, Guid workspaceId, string message, string? providerId, CancellationToken ct = default);
    Task<List<ModelProviderInfo>> GetAvailableModelsAsync(Guid userId, Guid orgId, CancellationToken ct = default);
    Task SetPreferenceAsync(Guid userId, Guid? workspaceId, string providerId, CancellationToken ct = default);
    Task<List<ConversationMessageDto>> GetConversationAsync(Guid userId, Guid workspaceId, CancellationToken ct = default);
    Task ClearConversationAsync(Guid userId, Guid workspaceId, CancellationToken ct = default);
}

public interface IAiKeyVault
{
    Task<string?> ResolveKeyAsync(Guid userId, Guid orgId, string providerId, CancellationToken ct = default);
    Task StoreKeyAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default);
    Task<bool> ValidateAndStoreAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default);

    /// <summary>The organization's own key for a provider; never falls back to a personal key.</summary>
    Task<string?> GetOrganizationKeyAsync(Guid orgId, string providerId, CancellationToken ct = default);

    /// <summary>The user's personal key for a provider; never falls back to an organization key.</summary>
    Task<string?> GetPersonalKeyAsync(Guid userId, string providerId, CancellationToken ct = default);

    /// <summary>
    /// Which providers have a saved key and when each was updated. Never returns key material.
    /// A non-null <paramref name="userId"/> lists personal keys; otherwise a non-null
    /// <paramref name="orgId"/> lists organization keys; with both null the list is empty.
    /// </summary>
    Task<IReadOnlyList<AiKeyStatus>> ListKeysAsync(Guid? orgId, Guid? userId, CancellationToken ct = default);

    /// <summary>Removes a saved key, with the same scope rule as <see cref="ListKeysAsync"/>. Returns false when none was saved.</summary>
    Task<bool> DeleteKeyAsync(Guid? orgId, Guid? userId, string providerId, CancellationToken ct = default);
}

/// <summary>Metadata about a saved key. <c>Scope</c> is "organization" or "personal"; the key itself is never included.</summary>
public record AiKeyStatus(string ProviderId, string Scope, DateTime UpdatedAt);

public record ModelChatRequest(List<ChatMessage> Messages, int MaxTokens = 4096);
public record ChatMessage(string Role, string Content);
public record ModelChatResponse(string Content, string ProviderId, int TokensUsed);
public record ModelProviderInfo(string ProviderId, string DisplayName, bool IsAvailable, string? UnavailableReason);
public record ConversationMessageDto(Guid Id, string Role, string Content, string ProviderId, DateTime Timestamp);
