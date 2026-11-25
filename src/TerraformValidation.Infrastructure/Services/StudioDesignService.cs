using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Shared design service for Visual Infra Studio. Preserves the existing
/// <see cref="IInfraDesignerService"/> behavior by delegating those contracts to the inner
/// designer service, and adds version history, autosave, and restore backed by full
/// <see cref="DesignVersion"/> snapshots. (Requirements 14.1–14.6)
/// </summary>
public sealed class StudioDesignService : IStudioDesignService
{
    /// <summary>Autosave is recorded at most once per this interval. (Requirement 14.1)</summary>
    public static readonly TimeSpan AutosaveInterval = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
    {
        WriteIndented = false
    };

    private readonly IInfraDesignerService _inner;
    private readonly IInfraDesignRepository _designRepository;
    private readonly IDesignVersionRepository _versionRepository;
    private readonly IAuditLogger _auditLogger;
    private readonly IStudioAuditWriter _auditWriter;
    private readonly IStudioTelemetry _telemetry;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<StudioDesignService> _logger;

    public StudioDesignService(
        IInfraDesignerService inner,
        IInfraDesignRepository designRepository,
        IDesignVersionRepository versionRepository,
        IAuditLogger auditLogger,
        IStudioAuditWriter auditWriter,
        IStudioTelemetry telemetry,
        ILogger<StudioDesignService> logger,
        TimeProvider? timeProvider = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _designRepository = designRepository ?? throw new ArgumentNullException(nameof(designRepository));
        _versionRepository = versionRepository ?? throw new ArgumentNullException(nameof(versionRepository));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _auditWriter = auditWriter ?? throw new ArgumentNullException(nameof(auditWriter));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    // -----------------------------------------------------------------------
    // Existing designer behavior (preserved via delegation, unchanged contracts)
    // -----------------------------------------------------------------------

    public async Task<InfraDesign> CreateDesignAsync(Guid orgId, Guid userId, string name, string? description, Guid? workspaceId, CancellationToken ct = default)
    {
        var design = await _inner.CreateDesignAsync(orgId, userId, name, description, workspaceId, ct);

        // AC 25.3: creating a design is an auditable action (actor/action/target/org/timestamp).
        await _auditWriter.RecordAsync(StudioAuditAction.Create, new StudioAuditContext
        {
            OrganizationId = orgId,
            Actor = userId.ToString(),
            TargetType = nameof(InfraDesign),
            TargetId = design.Id.ToString(),
            Details = new Dictionary<string, object> { ["name"] = design.Name },
        }, ct);

        return design;
    }

    public async Task<InfraDesign?> GetDesignAsync(Guid designId, CancellationToken ct = default)
    {
        var design = await _inner.GetDesignAsync(designId, ct);

        // AC 25.4: opening a design emits a telemetry event (no secret values are included).
        if (design is not null)
        {
            _telemetry.TrackDesignOpened(design.OrganizationId, design.Id, design.CreatedBy);
        }

        return design;
    }

    public Task<List<InfraDesign>> ListDesignsAsync(Guid orgId, int offset = 0, int limit = 50, CancellationToken ct = default)
        => _inner.ListDesignsAsync(orgId, offset, limit, ct);

    public Task UpdateDesignAsync(Guid designId, string name, string? description, string canvasJson, List<DesignNode> nodes, List<DesignEdge> edges, CancellationToken ct = default)
        => _inner.UpdateDesignAsync(designId, name, description, canvasJson, nodes, edges, ct);

    public Task DeleteDesignAsync(Guid designId, CancellationToken ct = default)
        => _inner.DeleteDesignAsync(designId, ct);

    public Task<DesignValidationResult> ValidateDesignAsync(Guid designId, CancellationToken ct = default)
        => _inner.ValidateDesignAsync(designId, ct);

    public async Task<GeneratedTerraformResult> GenerateTerraformAsync(Guid designId, CancellationToken ct = default)
    {
        var result = await _inner.GenerateTerraformAsync(designId, ct);

        // AC 25.4: generation emits a telemetry event scoped to the design's organization.
        var design = await _designRepository.GetByIdAsync(designId, ct);
        if (design is not null)
        {
            _telemetry.TrackGeneration(design.OrganizationId, design.Id, design.CreatedBy);
        }

        return result;
    }

    public async Task ExportToDirectoryAsync(Guid designId, string targetPath, CancellationToken ct = default)
    {
        await _inner.ExportToDirectoryAsync(designId, targetPath, ct);
        await EmitExportAsync(designId, "archive", ct);
    }

    public async Task ExportToWorkspaceAsync(Guid designId, Guid workspaceId, CancellationToken ct = default)
    {
        await _inner.ExportToWorkspaceAsync(designId, workspaceId, ct);
        await EmitExportAsync(designId, "workspace", ct);
    }

    /// <summary>
    /// Emits the export telemetry event and audit entry for a completed export (AC 25.3, 25.4). The
    /// design is loaded to resolve its organization; both signals are best-effort and never fail the
    /// export that already succeeded.
    /// </summary>
    private async Task EmitExportAsync(Guid designId, string target, CancellationToken ct)
    {
        var design = await _designRepository.GetByIdAsync(designId, ct);
        if (design is null)
        {
            return;
        }

        _telemetry.TrackExport(design.OrganizationId, design.Id, target, design.CreatedBy);

        await _auditWriter.RecordAsync(StudioAuditAction.Export, new StudioAuditContext
        {
            OrganizationId = design.OrganizationId,
            Actor = design.CreatedBy.ToString(),
            TargetType = nameof(InfraDesign),
            TargetId = design.Id.ToString(),
            Details = new Dictionary<string, object> { ["target"] = target },
        }, ct);
    }

    // -----------------------------------------------------------------------
    // Versioning, autosave, and restore
    // -----------------------------------------------------------------------

    public async Task<DesignVersion> SaveVersionAsync(
        Guid designId,
        Guid userId,
        string? label,
        List<DesignNode> nodes,
        List<DesignEdge> edges,
        string canvasJson,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(nodes, nameof(nodes));
        ArgumentNullException.ThrowIfNull(edges, nameof(edges));
        ArgumentNullException.ThrowIfNull(canvasJson, nameof(canvasJson));

        var design = await _designRepository.GetByIdAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        var trimmedLabel = string.IsNullOrWhiteSpace(label) ? null : label.Trim();

        _logger.LogInformation(
            "Saving {Kind} version for design {DesignId} by user {UserId}",
            trimmedLabel is null ? "manual" : "named", designId, userId);

        var snapshotJson = SerializeSnapshot(BuildSnapshot(canvasJson, nodes, edges));

        // A manual/named save persists the current state (AC 14.2) ...
        await PersistStateAsync(design, canvasJson, nodes, edges, ct);

        // ... and always records a version (AC 14.2, 14.3), never throttled.
        var version = await RecordVersionAsync(design, userId, trimmedLabel, isAutosave: false, snapshotJson, ct);

        await WriteAuditAsync(design, userId, "InfraDesign.VersionSaved",
            $"Recorded {(trimmedLabel is null ? "manual" : $"named '{trimmedLabel}'")} version {version.Id} for design '{design.Name}' (ID: {designId})", ct);

        // AC 25.4: a save emits a telemetry event (identifiers and counts only, no secret values).
        _telemetry.TrackDesignSaved(design.OrganizationId, design.Id, userId, new Dictionary<string, object?>
        {
            ["version_id"] = version.Id,
            ["node_count"] = nodes.Count,
            ["edge_count"] = edges.Count,
            ["named"] = trimmedLabel is not null,
        });

        return version;
    }

    public async Task<DesignVersion?> AutosaveAsync(
        Guid designId,
        Guid userId,
        List<DesignNode> nodes,
        List<DesignEdge> edges,
        string canvasJson,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(nodes, nameof(nodes));
        ArgumentNullException.ThrowIfNull(edges, nameof(edges));
        ArgumentNullException.ThrowIfNull(canvasJson, nameof(canvasJson));

        var design = await _designRepository.GetByIdAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        var snapshotJson = SerializeSnapshot(BuildSnapshot(canvasJson, nodes, edges));

        var latest = await _versionRepository.GetLatestAsync(designId, ct);
        if (latest is not null)
        {
            // AC 14.1: autosave only when changes exist since the last save.
            if (string.Equals(latest.SnapshotJson, snapshotJson, StringComparison.Ordinal))
            {
                _logger.LogDebug("Autosave skipped for design {DesignId}: no changes since last save", designId);
                return null;
            }

            // AC 14.1: autosave no more than once every 5 seconds.
            var elapsed = _timeProvider.GetUtcNow().UtcDateTime - latest.CreatedAt;
            if (elapsed < AutosaveInterval)
            {
                _logger.LogDebug(
                    "Autosave skipped for design {DesignId}: interval not elapsed ({Elapsed} < {Interval})",
                    designId, elapsed, AutosaveInterval);
                return null;
            }
        }

        await PersistStateAsync(design, canvasJson, nodes, edges, ct);
        var version = await RecordVersionAsync(design, userId, label: null, isAutosave: true, snapshotJson, ct);

        _logger.LogDebug("Autosaved design {DesignId} as version {VersionId}", designId, version.Id);

        return version;
    }

    public async Task<DesignVersion> RestoreVersionAsync(
        Guid designId,
        Guid versionId,
        Guid userId,
        CancellationToken ct = default)
    {
        var design = await _designRepository.GetByIdAsync(designId, ct)
            ?? throw new InvalidOperationException($"Infrastructure design '{designId}' not found.");

        var version = await _versionRepository.GetByIdAsync(versionId, ct)
            ?? throw new InvalidOperationException($"Design version '{versionId}' not found.");

        if (version.DesignId != designId)
        {
            throw new InvalidOperationException(
                $"Design version '{versionId}' does not belong to design '{designId}'.");
        }

        _logger.LogInformation("Restoring design {DesignId} to version {VersionId} by user {UserId}",
            designId, versionId, userId);

        var snapshot = DeserializeSnapshot(version.SnapshotJson);
        var (nodes, edges) = MaterializeSnapshot(designId, snapshot);

        // AC 14.5: replace the current Design state with the selected version's snapshot.
        await PersistStateAsync(design, snapshot.CanvasJson, nodes, edges, ct);

        // AC 14.5: record a new version representing the restore. The restore version
        // captures the same state that was restored, preserving snapshot fidelity (AC 14.6).
        var restoreLabel = $"Restore of {DescribeVersion(version)}";
        var restoreVersion = await RecordVersionAsync(design, userId, restoreLabel, isAutosave: false, version.SnapshotJson, ct);

        await WriteAuditAsync(design, userId, "InfraDesign.VersionRestored",
            $"Restored design '{design.Name}' (ID: {designId}) to version {versionId}; recorded restore version {restoreVersion.Id}", ct);

        return restoreVersion;
    }

    public async Task<IReadOnlyList<DesignVersion>> GetVersionHistoryAsync(
        Guid designId,
        CancellationToken ct = default)
    {
        // AC 14.4: reverse-chronological (newest first). Ordering is enforced by the repository.
        var history = await _versionRepository.GetHistoryAsync(designId, ct);
        return history;
    }

    // -----------------------------------------------------------------------
    // Snapshot (de)serialization helpers
    // -----------------------------------------------------------------------

    /// <summary>
    /// Builds a canonical snapshot from the given canvas state and graph. Nodes and edges are
    /// ordered by id so that two logically-equal designs serialize to byte-identical JSON,
    /// which makes autosave change-detection reliable. (Requirement 14.1)
    /// </summary>
    public static DesignSnapshot BuildSnapshot(string canvasJson, List<DesignNode> nodes, List<DesignEdge> edges)
    {
        ArgumentNullException.ThrowIfNull(nodes, nameof(nodes));
        ArgumentNullException.ThrowIfNull(edges, nameof(edges));

        var snapshotNodes = nodes
            .OrderBy(n => n.Id)
            .Select(n => new DesignSnapshotNode(
                n.Id,
                n.ResourceType,
                n.Label,
                n.TerraformName,
                n.PositionX,
                n.PositionY,
                n.Width,
                n.Height,
                string.IsNullOrWhiteSpace(n.ConfigJson) ? "{}" : n.ConfigJson,
                n.ParentNodeId))
            .ToList();

        var snapshotEdges = edges
            .OrderBy(e => e.Id)
            .Select(e => new DesignSnapshotEdge(
                e.Id,
                e.SourceNodeId,
                e.TargetNodeId,
                e.EdgeType,
                e.Label,
                e.ConfigJson))
            .ToList();

        return new DesignSnapshot(
            string.IsNullOrWhiteSpace(canvasJson) ? "{}" : canvasJson,
            snapshotNodes,
            snapshotEdges);
    }

    public static string SerializeSnapshot(DesignSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot, nameof(snapshot));
        return JsonSerializer.Serialize(snapshot, SnapshotJsonOptions);
    }

    public static DesignSnapshot DeserializeSnapshot(string? snapshotJson)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson))
        {
            return new DesignSnapshot("{}", new List<DesignSnapshotNode>(), new List<DesignSnapshotEdge>());
        }

        try
        {
            var snapshot = JsonSerializer.Deserialize<DesignSnapshot>(snapshotJson, SnapshotJsonOptions);
            return snapshot is null
                ? new DesignSnapshot("{}", new List<DesignSnapshotNode>(), new List<DesignSnapshotEdge>())
                : snapshot with
                {
                    CanvasJson = string.IsNullOrWhiteSpace(snapshot.CanvasJson) ? "{}" : snapshot.CanvasJson,
                    Nodes = snapshot.Nodes ?? new List<DesignSnapshotNode>(),
                    Edges = snapshot.Edges ?? new List<DesignSnapshotEdge>()
                };
        }
        catch (JsonException)
        {
            return new DesignSnapshot("{}", new List<DesignSnapshotNode>(), new List<DesignSnapshotEdge>());
        }
    }

    /// <summary>
    /// Rebuilds concrete <see cref="DesignNode"/>/<see cref="DesignEdge"/> entities for the given
    /// design from a snapshot. Node and edge ids are preserved so edge endpoints remain valid.
    /// </summary>
    public static (List<DesignNode> Nodes, List<DesignEdge> Edges) MaterializeSnapshot(Guid designId, DesignSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot, nameof(snapshot));

        var now = DateTime.UtcNow;

        var nodes = snapshot.Nodes.Select(n => new DesignNode
        {
            Id = n.Id,
            DesignId = designId,
            ResourceType = n.ResourceType,
            Label = n.Label,
            TerraformName = n.TerraformName,
            PositionX = n.PositionX,
            PositionY = n.PositionY,
            Width = n.Width,
            Height = n.Height,
            ConfigJson = string.IsNullOrWhiteSpace(n.ConfigJson) ? "{}" : n.ConfigJson,
            ParentNodeId = n.ParentNodeId,
            CreatedAt = now,
            UpdatedAt = now
        }).ToList();

        var edges = snapshot.Edges.Select(e => new DesignEdge
        {
            Id = e.Id,
            DesignId = designId,
            SourceNodeId = e.SourceNodeId,
            TargetNodeId = e.TargetNodeId,
            EdgeType = e.EdgeType,
            Label = e.Label,
            ConfigJson = e.ConfigJson,
            CreatedAt = now
        }).ToList();

        return (nodes, edges);
    }

    // -----------------------------------------------------------------------
    // Internal helpers
    // -----------------------------------------------------------------------

    private async Task PersistStateAsync(
        InfraDesign design,
        string canvasJson,
        List<DesignNode> nodes,
        List<DesignEdge> edges,
        CancellationToken ct)
    {
        design.CanvasJson = string.IsNullOrWhiteSpace(canvasJson) ? "{}" : canvasJson;
        design.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        await _designRepository.UpdateAsync(design, ct);
        await _designRepository.SaveGraphAsync(design.Id, nodes, edges, ct);
    }

    private async Task<DesignVersion> RecordVersionAsync(
        InfraDesign design,
        Guid userId,
        string? label,
        bool isAutosave,
        string snapshotJson,
        CancellationToken ct)
    {
        var version = new DesignVersion
        {
            Id = Guid.NewGuid(),
            OrganizationId = design.OrganizationId,
            DesignId = design.Id,
            BranchId = null,
            Label = label,
            IsAutosave = isAutosave,
            SnapshotJson = snapshotJson,
            CreatedBy = userId,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        };

        return await _versionRepository.AddAsync(version, ct);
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

    private static string DescribeVersion(DesignVersion version)
        => version.Label is { Length: > 0 } label
            ? $"'{label}'"
            : $"version from {version.CreatedAt:u}";
}
