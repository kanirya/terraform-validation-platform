using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Implements the reusable-component / shared-library workflow (Requirement 11).
///
/// <para>
/// The design deliberately keeps instances <em>sparse</em>: a <see cref="ComponentInstance"/>
/// stores only the properties that differ from its <see cref="Component"/> definition
/// (<see cref="ComponentInstance.OverridesJson"/>). An instance's effective configuration is
/// therefore always computed as <c>definition ∪ overrides</c> with overrides winning. This makes
/// propagation of definition edits automatic for every non-overridden property (AC 11.3) while an
/// override is never disturbed (AC 11.4), and it makes reset-overrides equivalent to a freshly
/// placed instance of the same version (AC 11.5, 11.10).
/// </para>
/// </summary>
public sealed class ComponentLibraryService : IComponentLibraryService
{
    private const string ComponentVersionPublishedEventType = "studio.library.version_published";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        WriteIndented = false,
    };

    private readonly IComponentLibraryRepository _repository;
    private readonly IInfraDesignRepository _designRepository;
    private readonly INotificationService _notifications;
    private readonly IOutboxWriter _outbox;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<ComponentLibraryService> _logger;

    public ComponentLibraryService(
        IComponentLibraryRepository repository,
        IInfraDesignRepository designRepository,
        INotificationService notifications,
        IOutboxWriter outbox,
        IAuditLogger auditLogger,
        ILogger<ComponentLibraryService> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _designRepository = designRepository ?? throw new ArgumentNullException(nameof(designRepository));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ---------------------------------------------------------------- Create (AC 11.1)

    public async Task<Component> CreateComponentAsync(
        Guid designId,
        IReadOnlyList<Guid> nodeIds,
        string name,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(nodeIds);
        if (nodeIds.Count == 0)
            throw new ArgumentException("A component requires at least one node.", nameof(nodeIds));

        var design = await _designRepository.GetByIdWithGraphAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        var selected = new HashSet<Guid>(nodeIds);
        var nodes = (design.Nodes ?? []).Where(n => selected.Contains(n.Id)).ToList();

        var missing = selected.Except(nodes.Select(n => n.Id)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException(
                $"Node(s) {string.Join(", ", missing)} do not belong to design '{designId}'.");

        // Only edges whose endpoints are both inside the selection become part of the component.
        var edges = (design.Edges ?? [])
            .Where(e => selected.Contains(e.SourceNodeId) && selected.Contains(e.TargetNodeId))
            .ToList();

        var definition = BuildDefinition(nodes, edges);

        var component = new Component
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            SourceDesignId = designId,
            Name = name.Trim(),
            DefinitionJson = Serialize(definition),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        var saved = await _repository.AddComponentAsync(component, ct);

        await SafeAuditAsync(design.OrganizationId, design.CreatedBy, "Studio.Component.Created",
            $"Created component '{component.Name}' from {nodes.Count} node(s) in design {designId} (ID: {saved.Id})", ct);

        _logger.LogInformation(
            "Created component {ComponentId} '{Name}' from {NodeCount} nodes of design {DesignId}",
            saved.Id, saved.Name, nodes.Count, designId);

        return saved;
    }

    // ---------------------------------------------------------------- Place (AC 11.2)

    public async Task<ComponentInstance> PlaceInstanceAsync(
        Guid designId,
        Guid componentId,
        WorldPoint at,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(at);

        var component = await _repository.GetComponentAsync(componentId, ct)
            ?? throw new InvalidOperationException($"Component '{componentId}' not found.");

        // Pin to the latest published version when the component has been published; otherwise the
        // instance tracks the live definition directly.
        var versions = await _repository.GetVersionsByComponentAsync(componentId, ct);
        var latest = versions.Count > 0 ? versions[^1] : null;

        var instance = new ComponentInstance
        {
            Id = Guid.NewGuid(),
            OrganizationId = component.OrganizationId,
            DesignId = designId,
            ComponentId = componentId,
            LibraryVersionId = latest?.Id,
            OverridesJson = "{}",
            SelectedVariant = null,
            PositionX = at.X,
            PositionY = at.Y,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        var saved = await _repository.AddInstanceAsync(instance, ct);

        _logger.LogInformation(
            "Placed instance {InstanceId} of component {ComponentId} on design {DesignId}",
            saved.Id, componentId, designId);

        return saved;
    }

    // ---------------------------------------------------------------- Propagate (AC 11.3, 11.4)

    public async Task PropagateUpdateAsync(
        Guid componentId,
        ComponentDefinition updated,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updated);

        var component = await _repository.GetComponentAsync(componentId, ct)
            ?? throw new InvalidOperationException($"Component '{componentId}' not found.");

        // Replacing the definition is all that is required: because every instance's effective
        // configuration is recomputed as definition ∪ overrides, the new definition flows through to
        // exactly the properties an instance has NOT overridden (AC 11.3), and overridden properties
        // keep their instance-local value (AC 11.4).
        component.DefinitionJson = Serialize(updated);
        component.UpdatedAt = DateTime.UtcNow;
        await _repository.UpdateComponentAsync(component, ct);

        // Touch instances so consumers observe the propagated change timestamp; overrides untouched.
        var instances = await _repository.GetInstancesByComponentAsync(componentId, ct);
        foreach (var instance in instances)
        {
            instance.UpdatedAt = DateTime.UtcNow;
            await _repository.UpdateInstanceAsync(instance, ct);
        }

        _logger.LogInformation(
            "Propagated definition update for component {ComponentId} to {InstanceCount} instance(s)",
            componentId, instances.Count);
    }

    // ---------------------------------------------------------------- Reset (AC 11.5, 11.10)

    public async Task ResetOverridesAsync(Guid instanceId, CancellationToken ct = default)
    {
        var instance = await _repository.GetInstanceAsync(instanceId, ct)
            ?? throw new InvalidOperationException($"Component instance '{instanceId}' not found.");

        instance.OverridesJson = "{}";
        instance.UpdatedAt = DateTime.UtcNow;
        await _repository.UpdateInstanceAsync(instance, ct);

        _logger.LogInformation("Reset overrides on instance {InstanceId}", instanceId);
    }

    // ---------------------------------------------------------------- Publish (AC 11.7)

    public async Task<LibraryVersion> PublishAsync(
        Guid componentId,
        LibraryScope scope,
        Guid? teamId,
        Guid publishedBy,
        CancellationToken ct = default)
    {
        if (scope == LibraryScope.Team && teamId is null)
            throw new ArgumentException("A team id is required when publishing to a team-scoped library.", nameof(teamId));
        if (scope == LibraryScope.Organization)
            teamId = null;

        var component = await _repository.GetComponentAsync(componentId, ct)
            ?? throw new InvalidOperationException($"Component '{componentId}' not found.");

        var library = await _repository.FindLibraryAsync(component.OrganizationId, scope, teamId, ct);
        if (library is null)
        {
            library = new Library
            {
                Id = Guid.NewGuid(),
                OrganizationId = component.OrganizationId,
                Scope = scope,
                TeamId = teamId,
                Name = scope == LibraryScope.Organization ? "Organization Library" : "Team Library",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };
            library = await _repository.AddLibraryAsync(library, ct);
        }

        var existing = await _repository.GetVersionsByComponentAsync(componentId, ct);
        var semVer = NextSemVer(existing);

        var version = new LibraryVersion
        {
            Id = Guid.NewGuid(),
            OrganizationId = component.OrganizationId,
            LibraryId = library.Id,
            ComponentId = componentId,
            SemVer = semVer,
            SnapshotJson = component.DefinitionJson, // immutable full snapshot at publish time
            PublishedAt = DateTime.UtcNow,
            PublishedBy = publishedBy,
        };

        var saved = await _repository.AddLibraryVersionAsync(version, ct);

        await SafeAuditAsync(component.OrganizationId, publishedBy, "Studio.Component.Published",
            $"Published component '{component.Name}' as {semVer} to {scope} library {library.Id} (version ID: {saved.Id})", ct);

        _logger.LogInformation(
            "Published component {ComponentId} as version {SemVer} ({VersionId}) to {Scope} library {LibraryId}",
            componentId, semVer, saved.Id, scope, library.Id);

        return saved;
    }

    // ---------------------------------------------------------------- Notify (AC 11.8)

    public async Task NotifyConsumersAsync(Guid libraryVersionId, CancellationToken ct = default)
    {
        var version = await _repository.GetLibraryVersionAsync(libraryVersionId, ct)
            ?? throw new InvalidOperationException($"Library version '{libraryVersionId}' not found.");

        var instances = await _repository.GetInstancesByComponentAsync(version.ComponentId, ct);

        // A consuming design is one holding at least one instance not already pinned to the new
        // version. Each design decides independently whether to update or stay (AC 11.8).
        var consumingDesignIds = instances
            .Where(i => i.LibraryVersionId != libraryVersionId)
            .Select(i => i.DesignId)
            .Distinct()
            .ToList();

        if (consumingDesignIds.Count == 0)
        {
            _logger.LogInformation(
                "Library version {VersionId} has no consuming designs to notify", libraryVersionId);
            return;
        }

        foreach (var designId in consumingDesignIds)
        {
            var payload = new
            {
                libraryVersionId = version.Id,
                libraryId = version.LibraryId,
                componentId = version.ComponentId,
                semVer = version.SemVer,
                designId,
                organizationId = version.OrganizationId,
            };

            // Transactional outbox row: committed atomically with the notification write below.
            _outbox.Enqueue(OutboxMessage.For(
                aggregateId: designId,
                eventType: ComponentVersionPublishedEventType,
                payload: payload));

            await _notifications.CreateNotificationsForEventAsync(new NotificationEvent(
                EventType: ComponentVersionPublishedEventType,
                Title: "Component update available",
                Message: $"A new version ({version.SemVer}) of a component used in this design is available.",
                ResourceType: "infra_design",
                ResourceId: designId,
                WorkspaceId: null,
                OrganizationId: version.OrganizationId), ct);
        }

        // Flush the enqueued outbox rows on the shared unit of work.
        await _repository.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Notified {DesignCount} consuming design(s) of library version {VersionId}",
            consumingDesignIds.Count, libraryVersionId);
    }

    // ---------------------------------------------------------------- Effective config

    public async Task<EffectiveComponentConfig> GetEffectiveConfigAsync(Guid instanceId, CancellationToken ct = default)
    {
        var instance = await _repository.GetInstanceAsync(instanceId, ct)
            ?? throw new InvalidOperationException($"Component instance '{instanceId}' not found.");

        var component = await _repository.GetComponentAsync(instance.ComponentId, ct)
            ?? throw new InvalidOperationException($"Component '{instance.ComponentId}' not found.");

        var definition = Deserialize(component.DefinitionJson);
        var overrides = ParseOverrides(instance.OverridesJson);

        return ComputeEffectiveConfig(definition, overrides);
    }

    // ---------------------------------------------------------------- Pure helpers

    /// <summary>
    /// Computes effective configuration by merging a component definition with an instance's sparse
    /// overrides. For each node, the merged map starts from the definition template and then applies
    /// the overrides for that node key, so overridden properties win and non-overridden properties
    /// reflect the current definition.
    /// </summary>
    public static EffectiveComponentConfig ComputeEffectiveConfig(
        ComponentDefinition definition,
        IReadOnlyDictionary<string, Dictionary<string, JsonElement>> overrides)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(overrides);

        var result = new Dictionary<string, IReadOnlyDictionary<string, JsonElement>>();

        foreach (var node in definition.Nodes)
        {
            var merged = new Dictionary<string, JsonElement>(node.Config);

            if (overrides.TryGetValue(node.Key, out var nodeOverrides))
            {
                foreach (var (property, value) in nodeOverrides)
                {
                    merged[property] = value; // override wins (AC 11.4)
                }
            }

            result[node.Key] = merged;
        }

        return new EffectiveComponentConfig(result);
    }

    private static ComponentDefinition BuildDefinition(List<DesignNode> nodes, List<DesignEdge> edges)
    {
        var definition = new ComponentDefinition();

        foreach (var node in nodes)
        {
            definition.Nodes.Add(new ComponentNodeDefinition
            {
                Key = node.Id.ToString(),
                ResourceType = node.ResourceType,
                Label = node.Label,
                TerraformName = node.TerraformName,
                Config = ParseConfig(node.ConfigJson),
            });
        }

        foreach (var edge in edges)
        {
            definition.Edges.Add(new ComponentEdgeDefinition
            {
                SourceKey = edge.SourceNodeId.ToString(),
                TargetKey = edge.TargetNodeId.ToString(),
                EdgeType = edge.EdgeType,
                Label = edge.Label,
            });
        }

        return definition;
    }

    private static string NextSemVer(List<LibraryVersion> existing)
    {
        // Minor-bump scheme: first publish is 1.0.0, then 1.1.0, 1.2.0, ...
        return $"1.{existing.Count}.0";
    }

    private static Dictionary<string, JsonElement> ParseConfig(string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson))
            return new();

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(configJson, JsonOptions)
                   ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    private static Dictionary<string, Dictionary<string, JsonElement>> ParseOverrides(string? overridesJson)
    {
        if (string.IsNullOrWhiteSpace(overridesJson))
            return new();

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, JsonElement>>>(
                       overridesJson, JsonOptions)
                   ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    private static string Serialize(ComponentDefinition definition)
        => JsonSerializer.Serialize(definition, JsonOptions);

    private static ComponentDefinition Deserialize(string? definitionJson)
    {
        if (string.IsNullOrWhiteSpace(definitionJson))
            return new();

        try
        {
            return JsonSerializer.Deserialize<ComponentDefinition>(definitionJson, JsonOptions)
                   ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    private async Task SafeAuditAsync(Guid orgId, Guid userId, string operation, string message, CancellationToken ct)
    {
        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                UserId = userId.ToString(),
                Operation = operation,
                Outcome = "success",
                Details = new Dictionary<string, object> { ["message"] = message },
                Timestamp = DateTime.UtcNow,
            }, ct);
        }
        catch (Exception ex)
        {
            // Auditing must never fail the primary operation.
            _logger.LogWarning(ex, "Failed to write audit entry for {Operation}", operation);
        }
    }
}
