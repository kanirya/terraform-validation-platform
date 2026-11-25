using System.Text.Json;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Orchestrates reusable design components and shared libraries (Requirement 11): capturing a
/// selection of nodes into a <see cref="Component"/>, placing <see cref="ComponentInstance"/>s,
/// propagating definition edits to non-overridden properties, resetting per-instance overrides,
/// publishing versioned <see cref="LibraryVersion"/> entries, and notifying consuming designs.
/// </summary>
public interface IComponentLibraryService
{
    /// <summary>
    /// Captures the given design nodes, their interconnecting edges, and their configuration into a
    /// new reusable component definition. (AC 11.1)
    /// </summary>
    Task<Component> CreateComponentAsync(Guid designId, IReadOnlyList<Guid> nodeIds, string name, CancellationToken ct = default);

    /// <summary>
    /// Places a fresh instance of a component on a design's canvas with no overrides. (AC 11.2)
    /// </summary>
    Task<ComponentInstance> PlaceInstanceAsync(Guid designId, Guid componentId, WorldPoint at, CancellationToken ct = default);

    /// <summary>
    /// Replaces a component's definition. Because instances store only sparse overrides and their
    /// effective configuration is computed against the current definition, the change propagates to
    /// exactly those instance properties that are not overridden. (AC 11.3, 11.4)
    /// </summary>
    Task PropagateUpdateAsync(Guid componentId, ComponentDefinition updated, CancellationToken ct = default);

    /// <summary>
    /// Clears an instance's overrides so its effective configuration once again equals the component
    /// definition — equivalent to a freshly placed instance of the same version. (AC 11.5, 11.10)
    /// </summary>
    Task ResetOverridesAsync(Guid instanceId, CancellationToken ct = default);

    /// <summary>
    /// Publishes the current component definition as an immutable, versioned entry in a team- or
    /// organization-scoped library. (AC 11.7)
    /// </summary>
    Task<LibraryVersion> PublishAsync(Guid componentId, LibraryScope scope, Guid? teamId, Guid publishedBy, CancellationToken ct = default);

    /// <summary>
    /// Notifies every design that consumes an older version of the component that a new library
    /// version is available, via the transactional outbox and notification mechanism. (AC 11.8)
    /// </summary>
    Task NotifyConsumersAsync(Guid libraryVersionId, CancellationToken ct = default);

    /// <summary>
    /// Computes an instance's effective configuration: the component definition merged with the
    /// instance's sparse overrides (overrides win).
    /// </summary>
    Task<EffectiveComponentConfig> GetEffectiveConfigAsync(Guid instanceId, CancellationToken ct = default);
}

/// <summary>A world-space canvas coordinate at which to place an instance.</summary>
public sealed record WorldPoint(double X, double Y);

/// <summary>
/// A structured component definition: the captured nodes, their configuration templates, and the
/// edges connecting them. Node keys are stable identifiers local to the component used to address
/// per-instance overrides.
/// </summary>
public sealed class ComponentDefinition
{
    public List<ComponentNodeDefinition> Nodes { get; set; } = new();
    public List<ComponentEdgeDefinition> Edges { get; set; } = new();
}

/// <summary>A single node within a <see cref="ComponentDefinition"/>.</summary>
public sealed class ComponentNodeDefinition
{
    /// <summary>Stable key local to the component; overrides are addressed by this key.</summary>
    public string Key { get; set; } = null!;
    public string ResourceType { get; set; } = null!;
    public string Label { get; set; } = "";
    public string TerraformName { get; set; } = "";

    /// <summary>The property template for this node (property name -> value).</summary>
    public Dictionary<string, JsonElement> Config { get; set; } = new();
}

/// <summary>A single edge within a <see cref="ComponentDefinition"/>, keyed by node <c>Key</c>.</summary>
public sealed class ComponentEdgeDefinition
{
    public string SourceKey { get; set; } = null!;
    public string TargetKey { get; set; } = null!;
    public string EdgeType { get; set; } = "reference";
    public string? Label { get; set; }
}

/// <summary>
/// An instance's effective configuration: the merged property map for every node in the component,
/// keyed by node <c>Key</c>.
/// </summary>
public sealed record EffectiveComponentConfig(
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement>> NodeConfigs);
