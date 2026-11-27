using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 21: Conversation Context Preservation
///
/// For any AI chat session within a workspace, all previous messages SHALL be included as
/// context when sending a new message to the model provider. When the user switches model
/// provider mid-conversation, the full conversation history SHALL be carried forward to the
/// new provider.
///
/// Component under test: AiChatService.ChatAsync.
///
/// Validates: Requirements 12.4, 12.5
/// </summary>
public class ConversationContextPreservationPropertyTests
{
    // Two provider ids so the generator can switch providers mid-conversation.
    private const string ProviderA = "p1";
    private const string ProviderB = "p2";

    /// <summary>
    /// A single conversation turn: the user message content plus which provider it is routed to.
    /// The provider choice lets the property exercise mid-conversation provider switches (Req 12.5).
    /// </summary>
    private static Gen<(string Content, string Provider)> TurnGen()
    {
        // Representative content, including empty, multi-line, code fences, and unicode.
        var contentPool = Gen.Elements(
            "hello",
            "explain this plan",
            "```hcl\nresource \"aws_s3_bucket\" \"b\" {}\n```",
            "",
            "line1\nline2",
            "über cost?",
            "what changed?");

        var providerPool = Gen.Elements(ProviderA, ProviderB);

        return contentPool.SelectMany(content =>
            providerPool.Select(provider => (content, provider)));
    }

    // 1..15 turns => at most 30 stored history messages, comfortably under the service's
    // 50-message history cap, so the full history is always forwarded (never truncated).
    private static Gen<List<(string Content, string Provider)>> ConversationGen() =>
        Gen.Choose(1, 15).SelectMany(n =>
            Gen.ListOf(TurnGen(), n).Select(list => list.ToList()));

    [Property(MaxTest = 100)]
    public Property EveryMessageForwardsFullPriorHistory_AcrossProviderSwitches()
    {
        return Prop.ForAll(Arb.From(ConversationGen()), turns =>
        {
            var userId = Guid.NewGuid();
            var workspaceId = Guid.NewGuid();

            var providerA = new RecordingProvider(ProviderA);
            var providerB = new RecordingProvider(ProviderB);
            var providers = new Dictionary<string, RecordingProvider>
            {
                [ProviderA] = providerA,
                [ProviderB] = providerB
            };

            var service = new AiChatService(
                new IModelProvider[] { providerA, providerB },
                new FakeKeyVault(),
                new FakePreferenceRepo(),
                new FakeConversationRepo(),
                new FakeWorkspaceRepo(workspaceId),
                new NullConfiguration(),
                new NullLogger<AiChatService>());

            // Mirror the conversation the service should be accumulating in the repository,
            // ordered exactly as GetHistoryAsync returns it (user then assistant, per turn).
            var expectedHistory = new List<ChatMessage>();

            for (var i = 0; i < turns.Count; i++)
            {
                var (rawContent, providerId) = turns[i];
                // Prefix with the turn index so every message is unique, letting the assertion
                // detect any ordering or omission bug in the forwarded context.
                var content = $"{i}:{rawContent}";

                var response = service
                    .ChatAsync(userId, workspaceId, content, providerId)
                    .GetAwaiter().GetResult();

                // The provider that handled this turn must have been sent the full prior
                // conversation history followed by the new user message (Req 12.4, 12.5).
                var expectedSent = new List<ChatMessage>(expectedHistory)
                {
                    new ChatMessage("user", content)
                };

                var actualSent = providers[providerId].LastRequest?.Messages;
                if (actualSent is null || !actualSent.SequenceEqual(expectedSent))
                    return false;

                // The service persists both the user message and the assistant reply, so the
                // history carried into the next turn (regardless of provider) grows by both.
                expectedHistory.Add(new ChatMessage("user", content));
                expectedHistory.Add(new ChatMessage("assistant", response.Content));
            }

            return true;
        });
    }

    // ---- Recording provider: captures the exact request it received ----

    private sealed class RecordingProvider : IModelProvider
    {
        private int _calls;

        public RecordingProvider(string providerId) => ProviderId = providerId;

        public string ProviderId { get; }
        public string DisplayName => ProviderId;
        public int MaxOutputTokens => 100_000;

        public ModelChatRequest? LastRequest { get; private set; }

        public Task<ModelChatResponse> SendAsync(ModelChatRequest request, string apiKey, CancellationToken ct = default)
        {
            // Snapshot the messages so later mutations cannot affect the captured request.
            LastRequest = request with { Messages = request.Messages.ToList() };
            var content = $"reply:{ProviderId}:{_calls++}";
            return Task.FromResult(new ModelChatResponse(content, ProviderId, 1));
        }

        public Task<bool> ValidateKeyAsync(string apiKey, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    // ---- Fakes ----

    // A key is always resolvable so ChatAsync proceeds to the provider.
    private sealed class FakeKeyVault : IAiKeyVault
    {
        public Task<string?> ResolveKeyAsync(Guid userId, Guid orgId, string providerId, CancellationToken ct = default)
            => Task.FromResult<string?>("api-key");

        public Task StoreKeyAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<bool> ValidateAndStoreAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<string?> GetOrganizationKeyAsync(Guid orgId, string providerId, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<string?> GetPersonalKeyAsync(Guid userId, string providerId, CancellationToken ct = default)
            => Task.FromResult<string?>(null);

        public Task<IReadOnlyList<AiKeyStatus>> ListKeysAsync(Guid? orgId, Guid? userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiKeyStatus>>(Array.Empty<AiKeyStatus>());

        public Task<bool> DeleteKeyAsync(Guid? orgId, Guid? userId, string providerId, CancellationToken ct = default)
            => Task.FromResult(false);
    }

    // Preferences are never consulted because every ChatAsync call passes an explicit providerId.
    private sealed class FakePreferenceRepo : IAiModelPreferenceRepository
    {
        public Task<AiModelPreference?> GetAsync(Guid userId, Guid? workspaceId, CancellationToken ct = default)
            => Task.FromResult<AiModelPreference?>(null);

        public Task<AiModelPreference> UpsertAsync(AiModelPreference preference, CancellationToken ct = default)
            => Task.FromResult(preference);
    }

    // Stores messages per workspace session in insertion order (user, then assistant),
    // mirroring the real repository's ordering contract.
    private sealed class FakeConversationRepo : IAiConversationRepository
    {
        private readonly List<AiConversationMessage> _messages = new();

        public Task<List<AiConversationMessage>> GetHistoryAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
            => Task.FromResult(_messages
                .Where(m => m.UserId == userId && m.WorkspaceId == workspaceId)
                .OrderBy(m => m.Timestamp)
                .ThenBy(m => _messages.IndexOf(m))
                .ToList());

        public Task AddMessageAsync(AiConversationMessage message, CancellationToken ct = default)
        {
            _messages.Add(message);
            return Task.CompletedTask;
        }

        public Task ClearHistoryAsync(Guid userId, Guid workspaceId, CancellationToken ct = default)
        {
            _messages.RemoveAll(m => m.UserId == userId && m.WorkspaceId == workspaceId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWorkspaceRepo : IWorkspaceRepository
    {
        private readonly WorkspaceEntity _workspace;

        public FakeWorkspaceRepo(Guid workspaceId) => _workspace = new WorkspaceEntity
        {
            Id = workspaceId,
            OrganizationId = Guid.NewGuid(),
            Name = "ws",
            TerraformDirectoryPath = "/tf",
            TfvarsFilePath = "/tf/terraform.tfvars.json",
            EnvironmentName = "dev"
        };

        public Task<WorkspaceEntity> AddAsync(WorkspaceEntity workspace, CancellationToken ct = default)
            => Task.FromResult(workspace);

        public Task<WorkspaceEntity?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<WorkspaceEntity?>(id == _workspace.Id ? _workspace : null);

        public Task<List<WorkspaceEntity>> GetAllAsync(string? environmentFilter = null, CancellationToken ct = default)
            => Task.FromResult(new List<WorkspaceEntity>());

        public Task UpdateAsync(WorkspaceEntity workspace, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> ExistsByNameAsync(string name, CancellationToken ct = default) => Task.FromResult(false);
    }

    // Minimal IConfiguration: the service only reads two keys via the indexer, both absent here
    // so it falls back to the default max-output-token limit.
    private sealed class NullConfiguration : IConfiguration
    {
        public string? this[string key]
        {
            get => null;
            set => throw new NotSupportedException();
        }

        public IEnumerable<IConfigurationSection> GetChildren() => Enumerable.Empty<IConfigurationSection>();
        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => throw new NotSupportedException();
        public IConfigurationSection GetSection(string key) => throw new NotSupportedException();
    }

    private sealed class NullLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => false;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) { }
    }
}
