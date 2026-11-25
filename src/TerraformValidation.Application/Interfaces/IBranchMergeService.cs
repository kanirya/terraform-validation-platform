using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Orchestrates design branching and three-way merge (Requirement 15): creating an isolated,
/// editable branch from a source version, computing a visual diff between two snapshots,
/// previewing a three-way merge (combining non-conflicting changes and flagging conflicts),
/// and completing a merge — which is blocked until every conflict is resolved — by recording
/// a merged <see cref="DesignVersion"/> on the target.
/// </summary>
public interface IBranchMergeService
{
    /// <summary>
    /// Creates an independent, editable branch of a Design initialized from
    /// <paramref name="sourceVersionId"/>. The branch head initially points at the source
    /// version so its state equals the source at creation. (AC 15.1)
    /// </summary>
    Task<DesignBranch> CreateBranchAsync(Guid designId, Guid sourceVersionId, string name, CancellationToken ct = default);

    /// <summary>
    /// Classifies every node id in the union of two snapshots into exactly one of added (only in
    /// <paramref name="right"/>), removed (only in <paramref name="left"/>), changed (in both with
    /// differing configuration), or unchanged (in both with equal configuration). (AC 15.3)
    /// </summary>
    DiffResult Diff(DesignSnapshot left, DesignSnapshot right);

    /// <summary>
    /// Computes a three-way merge preview. Non-conflicting changes from either side are combined
    /// into the merged result; a node changed differently on both sides (relative to
    /// <paramref name="baseSnap"/>) is reported as a conflict that must be resolved before the
    /// merge can complete. (AC 15.4)
    /// </summary>
    MergePreview PreviewMerge(DesignSnapshot baseSnap, DesignSnapshot ours, DesignSnapshot theirs);

    /// <summary>
    /// Completes a merge onto the target design (optionally a branch of it). Throws
    /// <see cref="MergeConflictException"/> if any conflict from the preview lacks a resolution —
    /// blocking completion until every conflict is resolved (AC 15.5) — otherwise records a
    /// <see cref="DesignVersion"/> on the target capturing the merged result. (AC 15.6)
    /// </summary>
    Task<DesignVersion> CompleteMergeAsync(Guid targetId, MergeResolution resolution, CancellationToken ct = default);
}

/// <summary>
/// The result of a visual diff between two snapshots. The four sets partition the union of the
/// node ids present in either snapshot: a node id appears in exactly one set. (AC 15.3)
/// </summary>
public sealed record DiffResult(
    IReadOnlyList<DesignSnapshotNode> AddedNodes,
    IReadOnlyList<DesignSnapshotNode> RemovedNodes,
    IReadOnlyList<NodeConfigChange> ChangedNodes,
    IReadOnlyList<DesignSnapshotNode> UnchangedNodes);

/// <summary>A node present in both snapshots whose configuration differs between them.</summary>
public sealed record NodeConfigChange(Guid NodeId, DesignSnapshotNode Before, DesignSnapshotNode After);

/// <summary>The way a node was changed differently on the two merge sides.</summary>
public enum MergeConflictKind
{
    /// <summary>Modified on both sides to differing configurations.</summary>
    ModifyModify,

    /// <summary>Modified on one side and removed on the other.</summary>
    ModifyDelete,

    /// <summary>Added on both sides with differing configurations under the same node id.</summary>
    AddAdd
}

/// <summary>
/// A single node that was changed differently on both merge sides and therefore requires user
/// resolution. Any of the snapshots may be <c>null</c> (for example, <see cref="Base"/> is null
/// for an add/add conflict, and one of <see cref="Ours"/>/<see cref="Theirs"/> is null for a
/// modify/delete conflict).
/// </summary>
public sealed record MergeConflict(
    Guid NodeId,
    MergeConflictKind Kind,
    DesignSnapshotNode? Base,
    DesignSnapshotNode? Ours,
    DesignSnapshotNode? Theirs);

/// <summary>
/// The outcome of <see cref="IBranchMergeService.PreviewMerge"/>: the automatically merged,
/// non-conflicting node and edge sets plus the conflicts that must be resolved before the merge
/// can complete. The final merged node set is <see cref="MergedNodes"/> combined with the
/// resolved value of each conflict.
/// </summary>
public sealed record MergePreview(
    DesignSnapshot BaseSnapshot,
    DesignSnapshot Ours,
    DesignSnapshot Theirs,
    IReadOnlyList<DesignSnapshotNode> MergedNodes,
    IReadOnlyList<DesignSnapshotEdge> MergedEdges,
    IReadOnlyList<MergeConflict> Conflicts)
{
    /// <summary>True when at least one conflict remains to be resolved. (AC 15.5)</summary>
    public bool HasConflicts => Conflicts.Count > 0;
}

/// <summary>How the user chose to resolve a single conflicting node.</summary>
public enum MergeChoice
{
    /// <summary>Keep the target ("ours") side's version of the node.</summary>
    TakeOurs,

    /// <summary>Keep the incoming ("theirs") side's version of the node.</summary>
    TakeTheirs,

    /// <summary>Keep the common base version of the node.</summary>
    TakeBase,

    /// <summary>Drop the node entirely from the merged result.</summary>
    Delete,

    /// <summary>Use a caller-supplied custom node value.</summary>
    Custom
}

/// <summary>A user's decision for one conflicting node.</summary>
public sealed record ConflictResolution(Guid NodeId, MergeChoice Choice, DesignSnapshotNode? CustomNode = null);

/// <summary>
/// The full input to <see cref="IBranchMergeService.CompleteMergeAsync"/>: the preview being
/// completed, the resolution for each conflict, the acting user, and optional target-branch and
/// label metadata for the recorded merged version.
/// </summary>
public sealed class MergeResolution
{
    /// <summary>The preview whose conflicts these resolutions apply to.</summary>
    public required MergePreview Preview { get; init; }

    /// <summary>The user completing the merge; recorded as the merged version's author.</summary>
    public required Guid MergedBy { get; init; }

    /// <summary>Resolutions, one per conflict reported in <see cref="Preview"/>.</summary>
    public IReadOnlyList<ConflictResolution> Resolutions { get; init; } = Array.Empty<ConflictResolution>();

    /// <summary>When set, the merged version is recorded on this branch of the target design.</summary>
    public Guid? TargetBranchId { get; init; }

    /// <summary>Optional label for the recorded merged version.</summary>
    public string? Label { get; init; }
}

/// <summary>
/// Thrown by <see cref="IBranchMergeService.CompleteMergeAsync"/> when unresolved conflicts remain,
/// blocking merge completion. (AC 15.5)
/// </summary>
public sealed class MergeConflictException : Exception
{
    public MergeConflictException(IReadOnlyList<Guid> unresolvedNodeIds)
        : base($"Merge is blocked by {unresolvedNodeIds.Count} unresolved conflict(s): "
               + string.Join(", ", unresolvedNodeIds))
        => UnresolvedNodeIds = unresolvedNodeIds;

    /// <summary>The node ids of the conflicts that still lack a resolution.</summary>
    public IReadOnlyList<Guid> UnresolvedNodeIds { get; }
}
