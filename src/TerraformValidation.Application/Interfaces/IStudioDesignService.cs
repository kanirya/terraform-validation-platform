using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// The Studio orchestration hub. It supersedes <see cref="IInfraDesignerService"/> while
/// preserving every one of its method contracts (so the existing <c>/api/v1/designer/*</c>
/// behavior is unchanged) and adds the Visual Infra Studio capabilities.
///
/// <para>
/// This iteration adds version history, autosave, and restore backed by full
/// <see cref="DesignVersion"/> snapshots. (Requirements 14.1–14.6)
/// </para>
/// </summary>
public interface IStudioDesignService : IInfraDesignerService
{
    /// <summary>
    /// Persists the current Nodes, Edges, and Canvas state and records a
    /// <see cref="DesignVersion"/>. When <paramref name="label"/> is supplied the version
    /// is a named version labeled with the provided name and the creating user; otherwise
    /// it is an unlabeled manual save. This is never throttled and always records a version.
    /// (Requirements 14.2, 14.3)
    /// </summary>
    Task<DesignVersion> SaveVersionAsync(
        Guid designId,
        Guid userId,
        string? label,
        List<DesignNode> nodes,
        List<DesignEdge> edges,
        string canvasJson,
        CancellationToken ct = default);

    /// <summary>
    /// Autosaves the Design. A version is recorded only when the incoming state differs
    /// from the most recent version and no more often than once every autosave interval
    /// (5 seconds). Returns the recorded version, or <c>null</c> when the autosave is
    /// skipped because there are no changes or the interval has not elapsed.
    /// (Requirement 14.1)
    /// </summary>
    Task<DesignVersion?> AutosaveAsync(
        Guid designId,
        Guid userId,
        List<DesignNode> nodes,
        List<DesignEdge> edges,
        string canvasJson,
        CancellationToken ct = default);

    /// <summary>
    /// Replaces the current Design state with the selected version's snapshot AND records
    /// a new version representing the restore. (Requirement 14.5)
    /// </summary>
    Task<DesignVersion> RestoreVersionAsync(
        Guid designId,
        Guid versionId,
        Guid userId,
        CancellationToken ct = default);

    /// <summary>
    /// Lists the Design's versions in reverse-chronological order (newest first) with their
    /// labels, authors, and timestamps. (Requirement 14.4)
    /// </summary>
    Task<IReadOnlyList<DesignVersion>> GetVersionHistoryAsync(
        Guid designId,
        CancellationToken ct = default);
}

/// <summary>
/// The full, self-contained snapshot of a Design at a point in time: its Canvas state plus
/// every Node and Edge. Serialized into <see cref="DesignVersion.SnapshotJson"/> so that a
/// restore reproduces the Design exactly. (Requirement 14.6 fidelity)
/// </summary>
public sealed record DesignSnapshot(
    string CanvasJson,
    List<DesignSnapshotNode> Nodes,
    List<DesignSnapshotEdge> Edges);

public sealed record DesignSnapshotNode(
    Guid Id,
    string ResourceType,
    string Label,
    string TerraformName,
    double PositionX,
    double PositionY,
    double Width,
    double Height,
    string ConfigJson,
    string? ParentNodeId);

public sealed record DesignSnapshotEdge(
    Guid Id,
    Guid SourceNodeId,
    Guid TargetNodeId,
    string EdgeType,
    string? Label,
    string? ConfigJson);
