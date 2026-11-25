using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="ComponentLibraryService"/> covering Requirement 11: component
/// creation from a selection, sparse-override effective config, override-aware propagation,
/// reset-override idempotence, versioned publish, and consumer notification.
/// </summary>
public class ComponentLibraryServiceTests
{
    private static ComponentLibraryService NewService(
        FakeComponentLibraryRepo repo,
        FakeDesignRepo designs,
        FakeNotifications notifications,
        FakeOutbox outbox)
        => new(
            repo,
            designs,
            notifications,
            outbox,
            new FakeAuditLogger(),
            NullLogger<ComponentLibraryService>.Instance);

    private static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    // ---------------------------------------------------------------- Create (AC 11.1)

    [Fact]
    public async Task CreateComponent_CapturesSelectedNodesAndInternalEdges()
    {
        var orgId = Guid.NewGuid();
        var designId = Guid.NewGuid();
        var n1 = new DesignNode { Id = Guid.NewGuid(), DesignId = designId, ResourceType = "aws_vpc", Label = "vpc", TerraformName = "main", ConfigJson = "{\"cidr_block\":\"10.0.0.0/16\"}" };
        var n2 = new DesignNode { Id = Guid.NewGuid(), DesignId = designId, ResourceType = "aws_subnet", Label = "subnet", TerraformName = "app", ConfigJson = "{\"cidr_block\":\"10.0.1.0/24\"}" };
        var n3 = new DesignNode { Id = Guid.NewGuid(), DesignId = designId, ResourceType = "aws_instance", Label = "ec2", TerraformName = "web", ConfigJson = "{}" };
        var eInternal = new DesignEdge { Id = Guid.NewGuid(), DesignId = designId, SourceNodeId = n2.Id, TargetNodeId = n1.Id, EdgeType = "reference" };
        var eExternal = new DesignEdge { Id = Guid.NewGuid(), DesignId = designId, SourceNodeId = n3.Id, TargetNodeId = n2.Id, EdgeType = "reference" };

        var design = new InfraDesign { Id = designId, OrganizationId = orgId, CreatedBy = Guid.NewGuid(), Name = "d", Nodes = { n1, n2 }, Edges = { eInternal, eExternal } };
        design.Nodes.Add(n3);

        var repo = new FakeComponentLibraryRepo();
        var designs = new FakeDesignRepo(design);
        var svc = NewService(repo, designs, new FakeNotifications(), new FakeOutbox());

        var component = await svc.CreateComponentAsync(designId, new[] { n1.Id, n2.Id }, "Networking");

        Assert.Equal(orgId, component.OrganizationId);
        Assert.Equal(designId, component.SourceDesignId);

        var def = JsonSerializer.Deserialize<ComponentDefinition>(component.DefinitionJson)!;
        Assert.Equal(2, def.Nodes.Count);
        // Only the edge whose endpoints are both inside the selection is captured.
        Assert.Single(def.Edges);
        Assert.Equal(n2.Id.ToString(), def.Edges[0].SourceKey);
        Assert.Equal(n1.Id.ToString(), def.Edges[0].TargetKey);
    }

    [Fact]
    public async Task CreateComponent_Throws_WhenNodeNotInDesign()
    {
        var designId = Guid.NewGuid();
        var design = new InfraDesign { Id = designId, OrganizationId = Guid.NewGuid(), CreatedBy = Guid.NewGuid(), Name = "d" };
        var svc = NewService(new FakeComponentLibraryRepo(), new FakeDesignRepo(design), new FakeNotifications(), new FakeOutbox());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.CreateComponentAsync(designId, new[] { Guid.NewGuid() }, "X"));
    }

    // ---------------------------------------------------------------- Effective config + overrides

    [Fact]
    public async Task EffectiveConfig_MergesDefinitionWithSparseOverrides_OverrideWins()
    {
        var (svc, repo, componentId, nodeKey) = await SeedComponentWithInstanceAsync();

        // Override only 'instance_type'; 'ami' is left to the definition.
        var instance = repo.Instances.Values.Single();
        instance.OverridesJson = $"{{\"{nodeKey}\":{{\"instance_type\":\"t3.large\"}}}}";

        var effective = await svc.GetEffectiveConfigAsync(instance.Id);

        var config = effective.NodeConfigs[nodeKey];
        Assert.Equal("t3.large", config["instance_type"].GetString());     // override wins (AC 11.4)
        Assert.Equal("ami-123", config["ami"].GetString());                 // non-overridden from definition (AC 11.3)
    }

    // ---------------------------------------------------------------- Propagate (AC 11.3, 11.4)

    [Fact]
    public async Task PropagateUpdate_ChangesNonOverriddenProps_ButKeepsOverrides()
    {
        var (svc, repo, componentId, nodeKey) = await SeedComponentWithInstanceAsync();

        var instance = repo.Instances.Values.Single();
        instance.OverridesJson = $"{{\"{nodeKey}\":{{\"instance_type\":\"t3.large\"}}}}";

        // New definition changes both ami (non-overridden) and instance_type (overridden).
        var updated = new ComponentDefinition
        {
            Nodes =
            {
                new ComponentNodeDefinition
                {
                    Key = nodeKey,
                    ResourceType = "aws_instance",
                    Label = "ec2",
                    TerraformName = "web",
                    Config = new()
                    {
                        ["ami"] = Json("\"ami-999\""),
                        ["instance_type"] = Json("\"t3.micro\""),
                    },
                },
            },
        };

        await svc.PropagateUpdateAsync(componentId, updated);

        var effective = await svc.GetEffectiveConfigAsync(instance.Id);
        var config = effective.NodeConfigs[nodeKey];
        Assert.Equal("ami-999", config["ami"].GetString());              // propagated (AC 11.3)
        Assert.Equal("t3.large", config["instance_type"].GetString());  // override preserved (AC 11.4)
    }

    // ---------------------------------------------------------------- Reset (AC 11.5, 11.10)

    [Fact]
    public async Task ResetOverrides_YieldsConfigEqualToFreshlyPlacedInstance()
    {
        var (svc, repo, componentId, nodeKey) = await SeedComponentWithInstanceAsync();

        var overridden = repo.Instances.Values.Single();
        overridden.OverridesJson = $"{{\"{nodeKey}\":{{\"instance_type\":\"t3.large\",\"ami\":\"ami-zzz\"}}}}";

        // A freshly placed instance for comparison.
        var fresh = await svc.PlaceInstanceAsync(Guid.NewGuid(), componentId, new WorldPoint(0, 0));

        await svc.ResetOverridesAsync(overridden.Id);

        var resetConfig = (await svc.GetEffectiveConfigAsync(overridden.Id)).NodeConfigs[nodeKey];
        var freshConfig = (await svc.GetEffectiveConfigAsync(fresh.Id)).NodeConfigs[nodeKey];

        Assert.Equal("{}", overridden.OverridesJson);
        Assert.Equal(freshConfig["ami"].GetString(), resetConfig["ami"].GetString());
        Assert.Equal(freshConfig["instance_type"].GetString(), resetConfig["instance_type"].GetString());
    }

    [Fact]
    public async Task ResetOverrides_IsIdempotent()
    {
        var (svc, repo, _, nodeKey) = await SeedComponentWithInstanceAsync();
        var instance = repo.Instances.Values.Single();
        instance.OverridesJson = $"{{\"{nodeKey}\":{{\"instance_type\":\"t3.large\"}}}}";

        await svc.ResetOverridesAsync(instance.Id);
        await svc.ResetOverridesAsync(instance.Id);

        Assert.Equal("{}", instance.OverridesJson);
    }

    // ---------------------------------------------------------------- Publish (AC 11.7)

    [Fact]
    public async Task Publish_CreatesVersionedLibraryEntry_ForOrgScope()
    {
        var (svc, repo, componentId, _) = await SeedComponentWithInstanceAsync();

        var v1 = await svc.PublishAsync(componentId, LibraryScope.Organization, null, Guid.NewGuid());
        var v2 = await svc.PublishAsync(componentId, LibraryScope.Organization, null, Guid.NewGuid());

        Assert.Equal("1.0.0", v1.SemVer);
        Assert.Equal("1.1.0", v2.SemVer);
        Assert.Equal(componentId, v1.ComponentId);
        // Both versions share one org-scoped library.
        Assert.Single(repo.Libraries.Values);
        Assert.Equal(LibraryScope.Organization, repo.Libraries.Values.Single().Scope);
    }

    [Fact]
    public async Task Publish_Throws_WhenTeamScopeMissingTeamId()
    {
        var (svc, _, componentId, _) = await SeedComponentWithInstanceAsync();
        await Assert.ThrowsAsync<ArgumentException>(
            () => svc.PublishAsync(componentId, LibraryScope.Team, null, Guid.NewGuid()));
    }

    // ---------------------------------------------------------------- Notify (AC 11.8)

    [Fact]
    public async Task NotifyConsumers_NotifiesConsumingDesigns_ViaOutboxAndNotifications()
    {
        var (svc, repo, componentId, _) = await SeedComponentWithInstanceAsync();
        var existingInstance = repo.Instances.Values.Single();

        // Publish a new version; the pre-existing instance is not pinned to it, so its design consumes it.
        var version = await svc.PublishAsync(componentId, LibraryScope.Organization, null, Guid.NewGuid());

        var notifications = new FakeNotifications();
        var outbox = new FakeOutbox();
        var svc2 = NewService(repo, new FakeDesignRepo(), notifications, outbox);

        await svc2.NotifyConsumersAsync(version.Id);

        Assert.Single(outbox.Messages);
        Assert.Equal(existingInstance.DesignId, outbox.Messages[0].AggregateId);
        Assert.Single(notifications.Events);
        Assert.Equal("infra_design", notifications.Events[0].ResourceType);
        Assert.Equal(existingInstance.DesignId, notifications.Events[0].ResourceId);
        Assert.True(repo.SaveChangesCount >= 1); // outbox rows flushed on the shared unit of work
    }

    // ---------------------------------------------------------------- Seed helper

    private static async Task<(ComponentLibraryService svc, FakeComponentLibraryRepo repo, Guid componentId, string nodeKey)>
        SeedComponentWithInstanceAsync()
    {
        var orgId = Guid.NewGuid();
        var designId = Guid.NewGuid();
        var nodeId = Guid.NewGuid();
        var node = new DesignNode
        {
            Id = nodeId,
            DesignId = designId,
            ResourceType = "aws_instance",
            Label = "ec2",
            TerraformName = "web",
            ConfigJson = "{\"ami\":\"ami-123\",\"instance_type\":\"t3.micro\"}",
        };
        var design = new InfraDesign { Id = designId, OrganizationId = orgId, CreatedBy = Guid.NewGuid(), Name = "d" };
        design.Nodes.Add(node);

        var repo = new FakeComponentLibraryRepo();
        var svc = NewService(repo, new FakeDesignRepo(design), new FakeNotifications(), new FakeOutbox());

        var component = await svc.CreateComponentAsync(designId, new[] { nodeId }, "Web");
        await svc.PlaceInstanceAsync(designId, component.Id, new WorldPoint(10, 20));

        return (svc, repo, component.Id, nodeId.ToString());
    }

    // ---------------------------------------------------------------- Fakes

    private sealed class FakeComponentLibraryRepo : IComponentLibraryRepository
    {
        public Dictionary<Guid, Component> Components { get; } = new();
        public Dictionary<Guid, ComponentInstance> Instances { get; } = new();
        public Dictionary<Guid, Library> Libraries { get; } = new();
        public Dictionary<Guid, LibraryVersion> Versions { get; } = new();

        public Task<Component?> GetComponentAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Components.TryGetValue(id, out var c) ? c : null);

        public Task<Component> AddComponentAsync(Component component, CancellationToken ct = default)
        {
            Components[component.Id] = component;
            return Task.FromResult(component);
        }

        public Task UpdateComponentAsync(Component component, CancellationToken ct = default)
        {
            Components[component.Id] = component;
            return Task.CompletedTask;
        }

        public Task<ComponentInstance?> GetInstanceAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Instances.TryGetValue(id, out var i) ? i : null);

        public Task<List<ComponentInstance>> GetInstancesByComponentAsync(Guid componentId, CancellationToken ct = default)
            => Task.FromResult(Instances.Values.Where(i => i.ComponentId == componentId).ToList());

        public Task<ComponentInstance> AddInstanceAsync(ComponentInstance instance, CancellationToken ct = default)
        {
            Instances[instance.Id] = instance;
            return Task.FromResult(instance);
        }

        public Task UpdateInstanceAsync(ComponentInstance instance, CancellationToken ct = default)
        {
            Instances[instance.Id] = instance;
            return Task.CompletedTask;
        }

        public Task<Library?> GetLibraryAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Libraries.TryGetValue(id, out var l) ? l : null);

        public Task<Library?> FindLibraryAsync(Guid orgId, LibraryScope scope, Guid? teamId, CancellationToken ct = default)
            => Task.FromResult(Libraries.Values.FirstOrDefault(
                l => l.OrganizationId == orgId && l.Scope == scope && l.TeamId == teamId));

        public Task<Library> AddLibraryAsync(Library library, CancellationToken ct = default)
        {
            Libraries[library.Id] = library;
            return Task.FromResult(library);
        }

        public Task<LibraryVersion?> GetLibraryVersionAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Versions.TryGetValue(id, out var v) ? v : null);

        public Task<List<LibraryVersion>> GetVersionsByComponentAsync(Guid componentId, CancellationToken ct = default)
            => Task.FromResult(Versions.Values.Where(v => v.ComponentId == componentId).OrderBy(v => v.PublishedAt).ToList());

        public Task<LibraryVersion> AddLibraryVersionAsync(LibraryVersion version, CancellationToken ct = default)
        {
            // Ensure deterministic ordering even when publishes happen within the same tick.
            if (version.PublishedAt == default)
                version.PublishedAt = DateTime.UtcNow.AddTicks(Versions.Count);
            Versions[version.Id] = version;
            return Task.FromResult(version);
        }

        public int SaveChangesCount { get; private set; }

        public Task SaveChangesAsync(CancellationToken ct = default)
        {
            SaveChangesCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDesignRepo : IInfraDesignRepository
    {
        private readonly InfraDesign? _design;
        public FakeDesignRepo(InfraDesign? design = null) => _design = design;

        public Task<InfraDesign?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_design);
        public Task<InfraDesign?> GetByIdWithGraphAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_design);
        public Task<List<InfraDesign>> GetByOrganizationAsync(Guid orgId, int offset = 0, int limit = 50, CancellationToken ct = default) => Task.FromResult(new List<InfraDesign>());
        public Task<InfraDesign> AddAsync(InfraDesign design, CancellationToken ct = default) => Task.FromResult(design);
        public Task UpdateAsync(InfraDesign design, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveGraphAsync(Guid designId, List<DesignNode> nodes, List<DesignEdge> edges, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeNotifications : INotificationService
    {
        public List<NotificationEvent> Events { get; } = new();
        public Task CreateNotificationsForEventAsync(NotificationEvent evt, CancellationToken ct = default)
        {
            Events.Add(evt);
            return Task.CompletedTask;
        }
        public Task<List<Notification>> GetNotificationsAsync(Guid userId, int limit = 20, bool unreadOnly = false, CancellationToken ct = default) => Task.FromResult(new List<Notification>());
        public Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(0);
        public Task MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeOutbox : IOutboxWriter
    {
        public List<OutboxMessage> Messages { get; } = new();
        public bool Saved { get; set; }
        public void Enqueue(OutboxMessage message) => Messages.Add(message);
    }

    private sealed class FakeAuditLogger : IAuditLogger
    {
        public Task LogAsync(AuditEntry entry, CancellationToken ct = default) => Task.CompletedTask;
        public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default) => Task.FromResult(new List<AuditEntry>());
    }
}
