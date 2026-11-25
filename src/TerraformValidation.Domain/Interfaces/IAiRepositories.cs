using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

public interface IAiApiKeyRepository
{
    Task<AiApiKey?> GetOrgKeyAsync(Guid orgId, string providerId, CancellationToken ct = default);
    Task<AiApiKey?> GetUserKeyAsync(Guid userId, string providerId, CancellationToken ct = default);
    Task<List<AiApiKey>> GetAllForOrgAsync(Guid orgId, CancellationToken ct = default);
    Task<AiApiKey> UpsertAsync(AiApiKey key, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public interface IAiModelPreferenceRepository
{
    Task<AiModelPreference?> GetAsync(Guid userId, Guid? workspaceId, CancellationToken ct = default);
    Task<AiModelPreference> UpsertAsync(AiModelPreference preference, CancellationToken ct = default);
}

public interface IAiConversationRepository
{
    Task<List<AiConversationMessage>> GetHistoryAsync(Guid userId, Guid workspaceId, CancellationToken ct = default);
    Task AddMessageAsync(AiConversationMessage message, CancellationToken ct = default);
    Task ClearHistoryAsync(Guid userId, Guid workspaceId, CancellationToken ct = default);
}
