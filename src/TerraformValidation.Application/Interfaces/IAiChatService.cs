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
}

public record ModelChatRequest(List<ChatMessage> Messages, int MaxTokens = 4096);
public record ChatMessage(string Role, string Content);
public record ModelChatResponse(string Content, string ProviderId, int TokensUsed);
public record ModelProviderInfo(string ProviderId, string DisplayName, bool IsAvailable, string? UnavailableReason);
public record ConversationMessageDto(Guid Id, string Role, string Content, string ProviderId, DateTime Timestamp);
