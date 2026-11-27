using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Agent;
using TerraformValidation.Infrastructure.Analysis;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.UnitTests.Agent;

/// <summary>A scripted model: each call returns the next scripted response and records what it was sent.</summary>
internal sealed class FakeLlm : IAgentLlmClient
{
    private int _callNumber;
    public List<Func<IReadOnlyList<AgentLlmMessage>, AgentLlmResponse>> Script { get; } = new();
    public List<List<AgentLlmMessage>> Calls { get; } = new();
    public List<string> SystemPrompts { get; } = new();
    public List<AgentLlmEndpoint> Endpoints { get; } = new();

    public Task<AgentLlmResponse> CompleteAsync(AgentLlmEndpoint endpoint, string systemPrompt, IReadOnlyList<AgentLlmMessage> messages,
        IReadOnlyList<AgentToolSpec> tools, int maxTokens, double temperature, CancellationToken ct)
    {
        lock (this)
        {
            Endpoints.Add(endpoint);
            Calls.Add(messages.ToList());
            SystemPrompts.Add(systemPrompt);
            var index = _callNumber++;
            return Task.FromResult(index < Script.Count ? Script[index](messages) : Text("Done."));
        }
    }

    public void Then(Func<IReadOnlyList<AgentLlmMessage>, AgentLlmResponse> step) => Script.Add(step);
    public void ThenTool(string name, object args) => Script.Add(_ => Tool(name, args));
    public void ThenText(string text) => Script.Add(_ => Text(text));

    private static int _ids;
    public static AgentLlmResponse Tool(string name, object args) =>
        new(null, new List<AgentToolCall> { new($"call_{Interlocked.Increment(ref _ids)}", name, JsonSerializer.Serialize(args)) }, 10, 5);

    public static AgentLlmResponse Text(string text) => new(text, new List<AgentToolCall>(), 10, 5);

    /// <summary>Tool results the model received in call <paramref name="call"/> (0-based).</summary>
    public List<AgentLlmMessage> ToolResults(int call) => Calls[call].Where(m => m.Role == "tool").ToList();
}

internal sealed class FakeScanner : IAwsResourceScanner
{
    public StateDriftReport Drift { get; set; } = new("success", 0, 0, 0, 0, 0, 0, new(), new(), new());
    public SecurityAuditReport Security { get; set; } = new("success", "low", new(), new(0, 0, 0, 0, 0));
    public CostScanReport Cost { get; set; } = new("success", 0, new(), 0);
    public int DriftCalls { get; private set; }

    public Task<LiveResourceReport> ScanLiveResourcesAsync(Guid workspaceId, CancellationToken ct = default) => ScanLiveResourcesAsync(workspaceId, null, ct);
    public Task<StateDriftReport> CompareStateWithLiveAsync(Guid workspaceId, CancellationToken ct = default) => CompareStateWithLiveAsync(workspaceId, null, ct);
    public Task<SecurityAuditReport> RunSecurityAuditAsync(Guid workspaceId, CancellationToken ct = default) => RunSecurityAuditAsync(workspaceId, null, ct);
    public Task<CostScanReport> ScanCostOptimizationsAsync(Guid workspaceId, CancellationToken ct = default) => ScanCostOptimizationsAsync(workspaceId, null, ct);

    public Task<LiveResourceReport> ScanLiveResourcesAsync(Guid workspaceId, string? target, CancellationToken ct = default) =>
        Task.FromResult(new LiveResourceReport("success", new(), new(), "Scanned 0 live resources."));
    public Task<StateDriftReport> CompareStateWithLiveAsync(Guid workspaceId, string? target, CancellationToken ct = default)
    {
        DriftCalls++;
        return Task.FromResult(Drift);
    }
    public Task<SecurityAuditReport> RunSecurityAuditAsync(Guid workspaceId, string? target, CancellationToken ct = default) => Task.FromResult(Security);
    public Task<CostScanReport> ScanCostOptimizationsAsync(Guid workspaceId, string? target, CancellationToken ct = default) => Task.FromResult(Cost);
}

internal sealed class FakeMerger : IVariableMerger
{
    public Dictionary<string, string> Terraform { get; } = new();
    public Dictionary<string, string> Environment { get; } = new();
    public HashSet<string> Sensitive { get; } = new();

    public Task<MergedVariables> MergeForRunAsync(Guid workspaceId, Guid orgId, CancellationToken ct = default) =>
        Task.FromResult(new MergedVariables(new(Terraform), new(Environment), new(), new(Sensitive)));
}

internal sealed class FakePaths : IWorkspacePathResolver
{
    public string ResolveWorkspaceDirectory(Guid workspaceId, string terraformDirectoryPath) => terraformDirectoryPath;
    public bool TryResolvePath(string workspaceDirectory, string relativePath, out string absolutePath, bool allowWorkspaceRoot = true)
    {
        absolutePath = Path.Combine(workspaceDirectory, relativePath);
        return true;
    }
}

internal sealed class FakeWorkspaceService : IWorkspaceService
{
    public List<Guid> Triggered { get; } = new();
    public Task<WorkspaceResponse> CreateAsync(CreateWorkspaceRequest request, CancellationToken ct = default, Guid? organizationId = null) => throw new NotImplementedException();
    public Task<WorkspaceResponse?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<List<WorkspaceResponse>> ListAsync(string? environmentFilter = null, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<WorkspaceResponse> UpdateAsync(Guid id, UpdateWorkspaceRequest request, CancellationToken ct = default) => throw new NotImplementedException();
    public Task DeleteAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
    public Task<Guid> TriggerRunAsync(Guid workspaceId, CancellationToken ct = default, bool refreshFirst = false, string? initiatedBy = null)
    {
        Triggered.Add(workspaceId);
        return Task.FromResult(Guid.NewGuid());
    }
    public Task<List<Run>> ListRunsForWorkspaceAsync(Guid workspaceId, string terraformDirectoryPath, CancellationToken ct = default) =>
        Task.FromResult(new List<Run>());
}

internal sealed class FakeAudit : IAuditLogger
{
    public List<AuditEntry> Entries { get; } = new();
    public Task LogAsync(AuditEntry entry, CancellationToken ct = default)
    {
        lock (Entries) Entries.Add(entry);
        return Task.CompletedTask;
    }
    public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default) => Task.FromResult(Entries.ToList());
}

/// <summary>An in-memory key vault that records which organizations it was asked about.</summary>
internal sealed class FakeKeyVault : IAiKeyVault
{
    public Dictionary<(Guid Org, string Provider), string> OrgKeys { get; } = new();
    public Dictionary<(Guid User, string Provider), string> UserKeys { get; } = new();
    public List<Guid> OrgLookups { get; } = new();
    public bool Throw { get; set; }

    public Task<string?> ResolveKeyAsync(Guid userId, Guid orgId, string providerId, CancellationToken ct = default) =>
        Task.FromResult(UserKeys.GetValueOrDefault((userId, providerId)) ?? OrgKeys.GetValueOrDefault((orgId, providerId)));

    public Task StoreKeyAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default)
    {
        if (userId is { } user) UserKeys[(user, providerId)] = apiKey;
        else if (orgId is { } org) OrgKeys[(org, providerId)] = apiKey;
        return Task.CompletedTask;
    }

    public async Task<bool> ValidateAndStoreAsync(Guid? orgId, Guid? userId, string providerId, string apiKey, CancellationToken ct = default)
    {
        await StoreKeyAsync(orgId, userId, providerId, apiKey, ct);
        return true;
    }

    public Task<string?> GetOrganizationKeyAsync(Guid orgId, string providerId, CancellationToken ct = default)
    {
        lock (OrgLookups) OrgLookups.Add(orgId);
        if (Throw) throw new InvalidOperationException("vault unavailable");
        return Task.FromResult(OrgKeys.GetValueOrDefault((orgId, providerId)));
    }

    public Task<string?> GetPersonalKeyAsync(Guid userId, string providerId, CancellationToken ct = default)
    {
        if (Throw) throw new InvalidOperationException("vault unavailable");
        return Task.FromResult(UserKeys.GetValueOrDefault((userId, providerId)));
    }

    public Task<IReadOnlyList<AiKeyStatus>> ListKeysAsync(Guid? orgId, Guid? userId, CancellationToken ct = default)
    {
        IReadOnlyList<AiKeyStatus> list = userId is { } user
            ? UserKeys.Keys.Where(k => k.User == user).Select(k => new AiKeyStatus(k.Provider, "personal", DateTime.UtcNow)).ToList()
            : orgId is { } org
                ? OrgKeys.Keys.Where(k => k.Org == org).Select(k => new AiKeyStatus(k.Provider, "organization", DateTime.UtcNow)).ToList()
                : new List<AiKeyStatus>();
        return Task.FromResult(list);
    }

    public Task<bool> DeleteKeyAsync(Guid? orgId, Guid? userId, string providerId, CancellationToken ct = default) =>
        Task.FromResult(userId is { } user ? UserKeys.Remove((user, providerId))
            : orgId is { } org && OrgKeys.Remove((org, providerId)));
}

/// <summary>An agent wired like the API (runner, toolbox, store, watcher) with fakes for the model and AWS.</summary>
internal sealed class AgentHarness : IDisposable
{
    public string Root { get; }
    public string SourceDir { get; }
    public Guid WorkspaceId { get; } = Guid.NewGuid();
    public FakeLlm Llm { get; } = new();
    public FakeScanner Scanner { get; } = new();
    public FakeMerger Merger { get; } = new();
    public FakeAudit Audit { get; } = new();
    public FakeWorkspaceService Workspaces { get; } = new();
    public FeatureFlagsConfig Flags { get; } = new() { EnableLocalstack = true };
    public AgentConfig Config { get; }
    public ServiceProvider Services { get; }
    public AgentRunner Runner => Services.GetRequiredService<AgentRunner>();
    public AgentStore Store => Services.GetRequiredService<AgentStore>();
    public AgentWatcher Watcher => Services.GetRequiredService<AgentWatcher>();

    public AgentHarness(bool modelConfigured = true, Action<FeatureFlagsConfig>? flags = null,
        IAiKeyVault? vault = null, Guid? localOrganizationId = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "tfvp-agent-tests", Guid.NewGuid().ToString("N")[..10]);
        SourceDir = Path.Combine(Root, "workspace dir"); // note the space
        Directory.CreateDirectory(SourceDir);
        flags?.Invoke(Flags);
        Config = new AgentConfig
        {
            DataDirectory = Path.Combine(Root, "agent-data"),
            MaxSteps = 12,
            BaseUrl = modelConfigured ? "http://fake-model.invalid/v1" : null,
        };

        var services = new ServiceCollection();
        services.AddLogging();
        var dbName = "agent-" + Guid.NewGuid().ToString("N");
        services.AddDbContext<PlatformDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddSingleton<IOptions<AgentConfig>>(Options.Create(Config));
        services.AddSingleton<IOptions<FeatureFlagsConfig>>(Options.Create(Flags));
        services.AddSingleton<IOptions<ExecutionConfig>>(Options.Create(new ExecutionConfig { WorkingDirectoryRoot = Path.Combine(Root, "work") }));
        services.AddSingleton<IOptions<LocalStackConfig>>(Options.Create(new LocalStackConfig()));
        services.AddSingleton<IVariableMerger>(Merger);
        services.AddSingleton<IWorkspacePathResolver, FakePaths>();
        services.AddSingleton<IAwsResourceScanner>(Scanner);
        services.AddSingleton<IPlanAnalyzer, PlanAnalyzer>();
        services.AddSingleton<IWorkspaceService>(Workspaces);
        services.AddSingleton<IAuditLogger>(Audit);
        services.AddSingleton<IAgentLlmClient>(Llm);
        services.AddSingleton<AgentStore>();
        services.AddScoped(_ => new AgentEndpointResolver(Config, new AiConfig { OpenAiApiKey = "", AnthropicApiKey = "" }, vault, _ => null, localOrganizationId));
        services.AddScoped<AgentToolbox>();
        services.AddSingleton<AgentRunner>();
        services.AddSingleton<AgentWatcher>();
        Services = services.BuildServiceProvider();

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        db.Workspaces.Add(new WorkspaceEntity
        {
            Id = WorkspaceId,
            Name = "demo",
            TerraformDirectoryPath = SourceDir,
            TfvarsFilePath = Path.Combine(SourceDir, "terraform.tfvars"),
            EnvironmentName = "dev",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        db.SaveChanges();
    }

    public string Write(string relativePath, string content)
    {
        var full = Path.Combine(SourceDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public string Read(string relativePath) => File.ReadAllText(Path.Combine(SourceDir, relativePath));

    public AgentSession NewSession(string mode = AgentModes.Auto, string target = AgentTargets.Aws, bool canChange = true) =>
        Runner.CreateSession(WorkspaceId, null, Guid.NewGuid().ToString(), mode, target, canChange, canChange);

    /// <summary>Waits for the session's background loop to finish.</summary>
    public async Task WaitAsync(AgentSession session)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            var loop = Runner.CurrentLoop(session.Id);
            if (loop is null && !Runner.IsRunning(session.Id)) return;
            if (loop is not null) await Task.WhenAny(loop, Task.Delay(1000));
            else await Task.Delay(20);
        }
        throw new TimeoutException("The agent loop did not finish.");
    }

    public async Task<AgentToolContext> ContextAsync(AgentSession session)
    {
        using var scope = Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<AgentToolbox>().CreateContextAsync(session, CancellationToken.None))!;
    }

    public void Dispose()
    {
        Services.Dispose();
        try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
    }
}
