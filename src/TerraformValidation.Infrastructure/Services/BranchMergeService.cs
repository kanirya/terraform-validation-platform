using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Server-side branching and three-way merge for Visual Infra Studio (Requirement 15).
///
/// <para>
/// A branch is an independent, editable line of a Design initialized from a source
/// <see cref="DesignVersion"/> (AC 15.1); edits recorded on it are isolated because they are
/// captured as versions that carry the branch id rather than mutating the source (AC 15.2).
/// The visual <see cref="Diff"/> partitions nodes into added/removed/changed/unchanged keyed by
/// stable node id (AC 15.3). <see cref="PreviewMerge"/> performs a three-way merge over node/edge
/// sets: non-conflicting changes from both sides are combined, and a node changed differently on
/// both sides is flagged as a conflict (AC 15.4). <see cref="CompleteMergeAsync"/> blocks while any
/// conflict is unresolved (AC 15.5) and otherwise records a merged <see cref="DesignVersion"/> on
/// the target (AC 15.6).
/// </para>
///
/// <para>
/// Configuration is the unit of comparison: two occurrences of the same node id are "equal" when
/// their canonicalized <c>ConfigJson</c> is equal (object key order and insignificant whitespace
/// are normalized away), matching Requirement 15.3's "changed configuration" wording.
/// </para>
/// </summary>
public sealed class BranchMergeService : IBranchMergeService
{
    private readonly IInfraDesignRepository _designRepository;
    private readonly IDesignVersionRepository _versionRepository;
    private readonly IDesignBranchRepository _branchRepository;
    private readonly IAuditLogger _auditLogger;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BranchMergeService> _logger;

    public BranchMergeService(
        IInfraDesignRepository designRepository,
        IDesignVersionRepository versionRepository,
        IDesignBranchRepository branchRepository,
        IAuditLogger auditLogger,
        ILogger<BranchMergeService> logger,
        TimeProvider? timeProvider = null)
    {
        _designRepository = designRepository ?? throw new ArgumentNullException(nameof(designRepository));
        _versionRepository = versionRepository ?? throw new ArgumentNullException(nameof(versionRepository));
        _branchRepository = branchRepository ?? throw new ArgumentNullException(nameof(branchRepository));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // -----------------------------------------------------------------------
    // Branch creation (AC 15.1, 15.2)
    // -----------------------------------------------------------------------

    public async Task<DesignBranch> CreateBranchAsync(
        Guid designId,
        Guid sourceVersionId,
        string name,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Branch name is required.", nameof(name));
        }

        var design = await _designRepository.GetByIdAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        var sourceVersion = await _versionRepository.GetByIdAsync(sourceVersionId, ct)
            ?? throw new InvalidOperationException($"Source version '{sourceVersionId}' not found.");

        if (sourceVersion.DesignId != designId)
        {
            throw new InvalidOperationException(
                $"Source version '{sourceVersionId}' does not belong to design '{designId}'.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // The branch head initially points at the source version so the branch's state equals the
        // source at creation. Subsequent branch edits are recorded as versions carrying this
        // branch's id, leaving the source design and sibling branches untouched. (AC 15.1, 15.2)
        var branch = new DesignBranch
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            DesignId = designId,
            Name = name.Trim(),
            SourceVersionId = sourceVersionId,
            HeadVersionId = sourceVersionId,
            CreatedAt = now
        };

        await _branchRepository.AddAsync(branch, ct);

        _logger.LogInformation("Created branch {BranchId} ('{Name}') for design {DesignId} from version {SourceVersionId}",
            branch.Id, branch.Name, designId, sourceVersionId);

        await WriteAuditAsync(design, sourceVersion.CreatedBy, "InfraDesign.BranchCreated",
            $"Created branch '{branch.Name}' (ID: {branch.Id}) for design '{design.Name}' from version {sourceVersionId}", ct);

        return branch;
    }

    // -----------------------------------------------------------------------
    // Visual diff (AC 15.3)
    // -----------------------------------------------------------------------

    public DiffResult Diff(DesignSnapshot left, DesignSnapshot right)
    {
        ArgumentNullException.ThrowIfNull(left, nameof(left));
        ArgumentNullException.ThrowIfNull(right, nameof(right));

        var leftById = IndexNodes(left);
        var rightById = IndexNodes(right);

        var added = new List<DesignSnapshotNode>();
        var removed = new List<DesignSnapshotNode>();
        var changed = new List<NodeConfigChange>();
        var unchanged = new List<DesignSnapshotNode>();

        foreach (var id in UnionIds(leftById, rightById))
        {
            var inLeft = leftById.TryGetValue(id, out var l);
            var inRight = rightById.TryGetValue(id, out var r);

            if (inRight && !inLeft)
            {
                added.Add(r!);
            }
            else if (inLeft && !inRight)
            {
                removed.Add(l!);
            }
            else if (ConfigEqual(l!, r!))
            {
                unchanged.Add(r!);
            }
            else
            {
                changed.Add(new NodeConfigChange(id, l!, r!));
            }
        }

        return new DiffResult(added, removed, changed, unchanged);
    }

    // -----------------------------------------------------------------------
    // Three-way merge preview (AC 15.4)
    // -----------------------------------------------------------------------

    public MergePreview PreviewMerge(DesignSnapshot baseSnap, DesignSnapshot ours, DesignSnapshot theirs)
    {
        ArgumentNullException.ThrowIfNull(baseSnap, nameof(baseSnap));
        ArgumentNullException.ThrowIfNull(ours, nameof(ours));
        ArgumentNullException.ThrowIfNull(theirs, nameof(theirs));

        var baseById = IndexNodes(baseSnap);
        var oursById = IndexNodes(ours);
        var theirsById = IndexNodes(theirs);

        var mergedNodes = new List<DesignSnapshotNode>();
        var conflicts = new List<MergeConflict>();

        foreach (var id in UnionIds(baseById, oursById, theirsById))
        {
            baseById.TryGetValue(id, out var b);
            oursById.TryGetValue(id, out var o);
            theirsById.TryGetValue(id, out var t);

            var oursChanged = !NodeStateEqual(b, o);
            var theirsChanged = !NodeStateEqual(b, t);

            if (!oursChanged && !theirsChanged)
            {
                // Untouched on both sides: keep the base value (may be absent).
                AddIfPresent(mergedNodes, b);
            }
            else if (oursChanged && !theirsChanged)
            {
                AddIfPresent(mergedNodes, o);
            }
            else if (!oursChanged && theirsChanged)
            {
                AddIfPresent(mergedNodes, t);
            }
            else if (NodeStateEqual(o, t))
            {
                // Both sides made the same change: no conflict.
                AddIfPresent(mergedNodes, o);
            }
            else
            {
                conflicts.Add(new MergeConflict(id, ClassifyConflict(b, o, t), b, o, t));
            }
        }

        var mergedEdges = MergeEdges(baseSnap, ours, theirs);

        return new MergePreview(baseSnap, ours, theirs, Order(mergedNodes), mergedEdges, conflicts);
    }

    // -----------------------------------------------------------------------
    // Complete merge (AC 15.5, 15.6)
    // -----------------------------------------------------------------------

    public async Task<DesignVersion> CompleteMergeAsync(
        Guid targetId,
        MergeResolution resolution,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(resolution, nameof(resolution));
        ArgumentNullException.ThrowIfNull(resolution.Preview, nameof(resolution.Preview));

        var preview = resolution.Preview;

        var resolutionsById = new Dictionary<Guid, ConflictResolution>();
        foreach (var r in resolution.Resolutions)
        {
            resolutionsById[r.NodeId] = r;
        }

        // AC 15.5: block completion while any conflict remains unresolved.
        var unresolved = preview.Conflicts
            .Where(c => !resolutionsById.ContainsKey(c.NodeId))
            .Select(c => c.NodeId)
            .ToList();

        if (unresolved.Count > 0)
        {
            _logger.LogWarning("Merge onto design {TargetId} blocked: {Count} unresolved conflict(s)",
                targetId, unresolved.Count);
            throw new MergeConflictException(unresolved);
        }

        var design = await _designRepository.GetByIdAsync(targetId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{targetId}' not found.");

        // Combine the auto-merged nodes with each resolved conflict's chosen value.
        var finalNodes = new List<DesignSnapshotNode>(preview.MergedNodes);
        foreach (var conflict in preview.Conflicts)
        {
            var resolved = ResolveConflictNode(conflict, resolutionsById[conflict.NodeId]);
            if (resolved is not null)
            {
                finalNodes.Add(resolved);
            }
        }

        var nodeIds = finalNodes.Select(n => n.Id).ToHashSet();

        // Never leave dangling edges: drop any merged edge whose endpoints are not in the final node set.
        var finalEdges = preview.MergedEdges
            .Where(e => nodeIds.Contains(e.SourceNodeId) && nodeIds.Contains(e.TargetNodeId))
            .ToList();

        var mergedSnapshot = new DesignSnapshot(
            string.IsNullOrWhiteSpace(preview.Ours.CanvasJson) ? "{}" : preview.Ours.CanvasJson,
            Order(finalNodes),
            OrderEdges(finalEdges));

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // AC 15.6: record a version on the target capturing the merged result.
        var version = new DesignVersion
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            DesignId = targetId,
            BranchId = resolution.TargetBranchId,
            Label = string.IsNullOrWhiteSpace(resolution.Label) ? "Merge" : resolution.Label!.Trim(),
            IsAutosave = false,
            SnapshotJson = StudioDesignService.SerializeSnapshot(mergedSnapshot),
            CreatedBy = resolution.MergedBy,
            CreatedAt = now
        };

        await _versionRepository.AddAsync(version, ct);

        // When merging onto a branch, advance its head to the merged version.
        if (resolution.TargetBranchId is Guid branchId)
        {
            var branch = await _branchRepository.GetByIdAsync(branchId, ct);
            if (branch is not null)
            {
                branch.HeadVersionId = version.Id;
                await _branchRepository.UpdateAsync(branch, ct);
            }
        }

        _logger.LogInformation(
            "Completed merge onto design {TargetId} as version {VersionId} ({NodeCount} nodes, {EdgeCount} edges)",
            targetId, version.Id, finalNodes.Count, finalEdges.Count);

        await WriteAuditAsync(design, resolution.MergedBy, "InfraDesign.MergeCompleted",
            $"Merged into design '{design.Name}' (ID: {targetId}); recorded merged version {version.Id}", ct);

        return version;
    }

    // -----------------------------------------------------------------------
    // Conflict classification and resolution
    // -----------------------------------------------------------------------

    private static MergeConflictKind ClassifyConflict(DesignSnapshotNode? b, DesignSnapshotNode? o, DesignSnapshotNode? t)
    {
        if (b is null)
        {
            // Absent from base but present (differently) on both sides.
            return MergeConflictKind.AddAdd;
        }

        if (o is null || t is null)
        {
            // Modified on one side, removed on the other.
            return MergeConflictKind.ModifyDelete;
        }

        return MergeConflictKind.ModifyModify;
    }

    private static DesignSnapshotNode? ResolveConflictNode(MergeConflict conflict, ConflictResolution resolution)
        => resolution.Choice switch
        {
            MergeChoice.TakeOurs => conflict.Ours,
            MergeChoice.TakeTheirs => conflict.Theirs,
            MergeChoice.TakeBase => conflict.Base,
            MergeChoice.Delete => null,
            MergeChoice.Custom => resolution.CustomNode
                ?? throw new ArgumentException(
                    $"Custom resolution for node '{conflict.NodeId}' requires a custom node value."),
            _ => throw new ArgumentOutOfRangeException(nameof(resolution), resolution.Choice, "Unknown merge choice.")
        };

    // -----------------------------------------------------------------------
    // Edge three-way merge
    // -----------------------------------------------------------------------

    /// <summary>
    /// Three-way merges edges keyed by stable edge id. Non-conflicting edge changes from either side
    /// are combined; when both sides change the same edge differently, the target ("ours") side wins
    /// deterministically. Dangling edges are pruned later against the final node set.
    /// </summary>
    private static List<DesignSnapshotEdge> MergeEdges(DesignSnapshot baseSnap, DesignSnapshot ours, DesignSnapshot theirs)
    {
        var baseById = IndexEdges(baseSnap);
        var oursById = IndexEdges(ours);
        var theirsById = IndexEdges(theirs);

        var merged = new List<DesignSnapshotEdge>();

        foreach (var id in UnionIds(baseById, oursById, theirsById))
        {
            baseById.TryGetValue(id, out var b);
            oursById.TryGetValue(id, out var o);
            theirsById.TryGetValue(id, out var t);

            var oursChanged = !EdgeStateEqual(b, o);
            var theirsChanged = !EdgeStateEqual(b, t);

            DesignSnapshotEdge? result;
            if (!oursChanged && !theirsChanged)
            {
                result = b;
            }
            else if (oursChanged && !theirsChanged)
            {
                result = o;
            }
            else if (!oursChanged && theirsChanged)
            {
                result = t;
            }
            else
            {
                // Both changed: prefer the target side deterministically.
                result = o ?? t;
            }

            if (result is not null)
            {
                merged.Add(result);
            }
        }

        return merged;
    }

    // -----------------------------------------------------------------------
    // Node / edge equality and indexing helpers
    // -----------------------------------------------------------------------

    private static Dictionary<Guid, DesignSnapshotNode> IndexNodes(DesignSnapshot snapshot)
    {
        var map = new Dictionary<Guid, DesignSnapshotNode>();
        foreach (var node in snapshot.Nodes ?? Enumerable.Empty<DesignSnapshotNode>())
        {
            map[node.Id] = node;
        }

        return map;
    }

    private static Dictionary<Guid, DesignSnapshotEdge> IndexEdges(DesignSnapshot snapshot)
    {
        var map = new Dictionary<Guid, DesignSnapshotEdge>();
        foreach (var edge in snapshot.Edges ?? Enumerable.Empty<DesignSnapshotEdge>())
        {
            map[edge.Id] = edge;
        }

        return map;
    }

    private static IEnumerable<Guid> UnionIds<T>(params IReadOnlyDictionary<Guid, T>[] maps)
    {
        var ids = new SortedSet<Guid>();
        foreach (var map in maps)
        {
            foreach (var id in map.Keys)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>Two node occurrences are equal when both are absent, or both present with equal config.</summary>
    private static bool NodeStateEqual(DesignSnapshotNode? a, DesignSnapshotNode? b)
    {
        if (a is null && b is null)
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return ConfigEqual(a, b);
    }

    private static bool ConfigEqual(DesignSnapshotNode a, DesignSnapshotNode b)
        => string.Equals(CanonicalJson(a.ConfigJson), CanonicalJson(b.ConfigJson), StringComparison.Ordinal);

    /// <summary>Two edge occurrences are equal when both are absent, or both present with equal content.</summary>
    private static bool EdgeStateEqual(DesignSnapshotEdge? a, DesignSnapshotEdge? b)
    {
        if (a is null && b is null)
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        return a.SourceNodeId == b.SourceNodeId
            && a.TargetNodeId == b.TargetNodeId
            && string.Equals(a.EdgeType, b.EdgeType, StringComparison.Ordinal)
            && string.Equals(a.Label, b.Label, StringComparison.Ordinal)
            && string.Equals(CanonicalJson(a.ConfigJson), CanonicalJson(b.ConfigJson), StringComparison.Ordinal);
    }

    private static void AddIfPresent(List<DesignSnapshotNode> target, DesignSnapshotNode? node)
    {
        if (node is not null)
        {
            target.Add(node);
        }
    }

    private static List<DesignSnapshotNode> Order(List<DesignSnapshotNode> nodes)
        => nodes.OrderBy(n => n.Id).ToList();

    private static List<DesignSnapshotEdge> OrderEdges(List<DesignSnapshotEdge> edges)
        => edges.OrderBy(e => e.Id).ToList();

    /// <summary>
    /// Produces a canonical string form of a JSON config so that comparisons ignore object key
    /// order and insignificant whitespace. Falls back to the raw string when the input is not
    /// valid JSON.
    /// </summary>
    private static string CanonicalJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return "{}";
        }

        try
        {
            var node = JsonNode.Parse(json);
            return Canonicalize(node);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static string Canonicalize(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return "null";
            case JsonObject obj:
                var members = obj
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => JsonSerializer.Serialize(kv.Key) + ":" + Canonicalize(kv.Value));
                return "{" + string.Join(",", members) + "}";
            case JsonArray arr:
                return "[" + string.Join(",", arr.Select(Canonicalize)) + "]";
            default:
                return node.ToJsonString();
        }
    }

    private async Task WriteAuditAsync(InfraDesign design, Guid userId, string operation, string message, CancellationToken ct)
    {
        await _auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            UserId = userId.ToString(),
            Operation = operation,
            Outcome = "success",
            Details = new Dictionary<string, object> { ["message"] = message },
            Timestamp = _timeProvider.GetUtcNow().UtcDateTime
        }, ct);
    }
}
