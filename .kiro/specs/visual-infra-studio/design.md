# Design Document

## Overview

Visual Infra Studio is a real-time collaborative, drag-and-drop visual design environment for cloud infrastructure — a "Figma for infrastructure." It is a **superset** of the existing React Flow-based designer (`InfraDesignerPage`, `infra-designer/*` components, `InfraDesignerController`, `InfraDesignerService`, `HclGenerator`, `ResourceSchemaProvider`, and the `InfraDesign`/`DesignNode`/`DesignEdge` entities). The Studio preserves backward compatibility with existing designs and the `/api/v1/designer/*` API surface while layering on an infinite canvas, multiplayer collaboration, reusable component libraries, branching, comments/review, a plugin ecosystem, versioning, and commercial-readiness features.

This design is grounded in the platform's established stack and conventions:

- **Backend:** .NET (Clean Architecture: `Domain`, `Application`, `Infrastructure`, `Api`, `Workers`), EF Core + PostgreSQL with **Row-Level Security (RLS)** for org isolation (see `EnableRowLevelSecurity` migration), Redis for caching/presence, and a **transactional outbox** (`OutboxMessage`, `OutboxDrainBackgroundService`) for reliable side effects.
- **Realtime:** raw WebSocket bridges (`WebSocketStream`, `TerminalBridge`, `LspBridge`) rather than SignalR. Studio collaboration extends this pattern with a per-Design **CollabBridge** WebSocket endpoint.
- **Frontend:** React + TypeScript (Vite), CSS Modules, Radix primitives, a `ThemeProvider`, and existing `infra-designer` components. The Studio introduces a canvas engine, CRDT document, and panel system while reusing existing API clients.
- **Terraform tooling:** existing `IHclGenerator`, `ITerraformValidateService`, `ICostEstimatorService` (Infracost), `IPolicyEngine` (OPA), and `IAwsResourceScanner` are surfaced inside the Studio.

### Design Goals

1. **Compatibility first** — read/write existing `canvasJson`, `DesignNode`, `DesignEdge` structures; the Studio must open designs created by the basic designer.
2. **Correctness of generation** — Terraform generation and import must round-trip for recognized resources, and generated HCL must be injection-safe and `terraform fmt`-equivalent.
3. **Conflict-free collaboration** — concurrent editing converges deterministically via a CRDT, with per-user undo.
4. **Scale** — responsive canvas up to 5000 nodes via viewport virtualization and granular re-render.
5. **Tenant isolation and least privilege** — every artifact is org-scoped by RLS; roles gate every action; plugins run sandboxed.

### Scope Boundaries

The Studio reuses (does not re-implement) the platform's auth, org context (`IOrgContextAccessor`), audit logging (`IAuditLogger`), notifications (`INotificationService`), workspace/VCS export plumbing, cost/policy engines, and account scanner. New subsystems are: the canvas engine, CRDT collaboration transport, HCL parser (import), component/library model, branching/diff/merge, plugin sandbox host, and the Studio-specific entities.

---

## Architecture

### System Context

```mermaid
graph TB
    subgraph Client["Studio Client (React + TS)"]
        Canvas["Canvas Engine<br/>(viewport, render, virtualization)"]
        CRDT["CRDT Doc<br/>(nodes/edges/canvas)"]
        Panels["Panels<br/>(palette, properties, comments, versions)"]
        CodePane["Live Code Pane<br/>(Monaco)"]
        PluginHost["Plugin Sandbox Host<br/>(iframe/worker)"]
    end

    subgraph API["TerraformValidation.Api"]
        StudioCtrl["StudioController<br/>/api/v1/studio/*"]
        DesignerCtrl["InfraDesignerController<br/>/api/v1/designer/* (compat)"]
        CollabBridge["CollabBridge<br/>(WebSocket per Design)"]
    end

    subgraph App["Application / Infrastructure"]
        StudioSvc["StudioDesignService"]
        GenSvc["IHclGenerator (extended)"]
        ImportSvc["ITerraformImporter (new)"]
        CompSvc["IComponentLibraryService"]
        BranchSvc["IBranchMergeService"]
        CollabSvc["ICollaborationService"]
        PluginSvc["IPluginRegistryService"]
        Validate["ITerraformValidateService"]
        Cost["ICostEstimatorService"]
        Policy["IPolicyEngine"]
        Scanner["IAwsResourceScanner"]
    end

    subgraph Stores["Stores"]
        PG[("PostgreSQL<br/>RLS per org")]
        Redis[("Redis<br/>presence + pub/sub")]
        Outbox[("Outbox<br/>notifications/exports")]
    end

    Canvas --> CRDT
    CRDT <-->|ops + presence| CollabBridge
    Panels --> StudioCtrl
    CodePane --> StudioCtrl
    PluginHost -.capability-gated.-> StudioCtrl
    StudioCtrl --> StudioSvc
    DesignerCtrl --> StudioSvc
    StudioSvc --> GenSvc & ImportSvc & CompSvc & BranchSvc
    CollabBridge --> CollabSvc
    CollabSvc --> Redis
    StudioSvc --> PG
    StudioSvc --> Validate & Cost & Policy & Scanner
    StudioSvc --> Outbox
```

### Layered Responsibilities

| Layer | New/Extended Elements | Responsibility |
|-------|----------------------|----------------|
| Domain | `Component`, `ComponentInstance`, `Library`, `LibraryVersion`, `DesignVersion`, `DesignBranch`, `DesignComment`, `CommentReply`, `DesignCollaborator`, `ShareLink`, `PluginInstallation`, `PresenceRecord`, `PlanQuota` | Entities + invariants |
| Application | `IStudioDesignService`, `ITerraformImporter`, `IComponentLibraryService`, `IBranchMergeService`, `ICollaborationService`, `IPluginRegistryService`, `IShareLinkService`, `IQuotaService`, DTOs | Contracts + orchestration |
| Infrastructure | `HclGenerator` (extended), `HclParser`, `TerraformFormatter`, `ComponentLibraryService`, `BranchMergeService`, `CollaborationService`, `PluginRegistryService`, layout engine adapter | Implementations |
| Api | `StudioController`, `CollabBridge`, `ShareLinkController`, presence endpoints | HTTP + WebSocket surface |
| Client | Canvas engine, CRDT doc, panels, plugin host | Rendering + interaction |

### Collaboration Data Flow

The CRDT (client-authoritative, server-relayed) is the core of multiplayer correctness. Editing operations mutate a shared document (nodes/edges/canvas map), producing CRDT updates that are broadcast over the per-Design `CollabBridge` WebSocket and relayed to all participants via Redis pub/sub (supporting multiple API instances). Presence (cursors, selections, follow targets, locks) is ephemeral state stored in a Redis hash keyed by Design and expired via TTL.

```mermaid
sequenceDiagram
    participant A as User A
    participant Bridge as CollabBridge (WS)
    participant Redis
    participant B as User B
    A->>Bridge: CRDT update (move node)
    Bridge->>Redis: publish design:{id}:ops
    Redis-->>Bridge: fan-out to subscribers
    Bridge-->>B: CRDT update
    B->>B: merge (converges)
    A->>Bridge: presence (cursor)
    Bridge->>Redis: HSET presence design:{id} userA (TTL)
    Bridge-->>B: presence update
    Note over A,B: On disconnect, TTL expiry removes presence ≤5s
```

Persistence is decoupled from realtime: the server periodically snapshots the CRDT document to the `InfraDesign.CanvasJson` plus normalized `DesignNode`/`DesignEdge` rows (autosave ≤ once/5s), and records `DesignVersion` snapshots on manual save.

### Backward Compatibility Strategy

- The `InfraDesign.CanvasJson` remains the canonical serialized canvas; the Studio stores its richer canvas state (viewport, background, grouping, z-order) as additive keys, ignored by the old designer.
- Normalized `DesignNode`/`DesignEdge` rows continue to be the source of truth for generation, so existing generate/validate/export paths keep working unchanged.
- The existing `/api/v1/designer/*` endpoints remain; `StudioController` adds new capabilities under `/api/v1/studio/*` and shares `IStudioDesignService` (which supersedes `IInfraDesignerService` while remaining behavior-compatible).

---

## Components and Interfaces

### Canvas Engine (Client)

Responsible for Requirements 1, 2, 3, 22. Built on React Flow / @xyflow with a custom viewport controller.

- **ViewportController** — pan/zoom math, zoom clamped to [0.1, 4.0], zoom-toward-pointer, fit-to-view / zoom-to-selection with ≥40-unit margin, minimap sync, ruler + background rendering. Persists viewport into canvas state; restores on open (fit-to-view fallback).
- **SnapEngine** — grid snapping to configured increment; smart alignment guides at ≤4-unit edge/center alignment; equal-spacing detection at ≤4-unit gap match; arrow-key nudge (1 unit) and large-nudge (10 units); align/distribute/z-order commands.
- **SelectionModel** — single/additive/marquee selection, select-all, escape-to-clear, click-empty-to-clear, selection bounding box.
- **VirtualizedRenderer** — renders only nodes intersecting/near the viewport; per-node memoization so single-property edits re-render only the node and its connected edges.

```typescript
interface ViewportState { x: number; y: number; zoom: number; } // zoom in [0.1, 4.0]

interface CanvasState {
  viewport: ViewportState;
  background: 'dots' | 'grid';
  gridSpacing: number;
  showRulers: boolean;
  snapToGrid: boolean;
}

interface ViewportController {
  zoomToward(point: ScreenPoint, delta: number): ViewportState; // keeps point stationary, clamps zoom
  fitToView(nodes: NodeBounds[], margin: number): ViewportState;
  zoomToSelection(selected: NodeBounds[], margin: number): ViewportState;
  screenToWorld(p: ScreenPoint): WorldPoint;
  worldToScreen(p: WorldPoint): ScreenPoint;
}
```

### CRDT Document (Client + Server relay)

Responsible for Requirements 12, 20, 24. Uses Yjs. The document holds a `Y.Map` of nodes, a `Y.Map` of edges, and a `Y.Map` for canvas state. Node configuration is itself a nested `Y.Map` so concurrent edits to *different* properties merge losslessly, and concurrent edits to the *same* property converge deterministically via Yjs's last-writer-wins register with a total order on (lamport clock, clientId).

- **Per-user undo** via `Y.UndoManager` scoped to the local client's origin, so undo reverts only the local user's operations.
- **Offline queue** — local edits continue when disconnected; the CRDT update log is buffered and flushed on reconnect; merge is automatic and lossless for accepted operations.
- **Node locking** — a lock is a presence-backed claim recorded in the canvas map (`locks[nodeId] = userId`); clients refuse to apply local mutations to a node locked by another user.

```typescript
interface CollabClient {
  connect(designId: string, token: string): Promise<void>;
  applyLocal(op: EditOp): void;         // records on local undo stack
  onRemote(cb: (op: EditOp) => void): void;
  presence: PresenceChannel;            // cursor, selection, followTarget
  undo(): void;                         // local-origin only
  redo(): void;
  lock(nodeId: string): boolean;
  unlock(nodeId: string): void;
}
```

### HCL Generation (Server) — extends existing `HclGenerator`

Responsible for Requirement 7, and safety Requirement 27.1/27.2. The existing `HclGenerator` already emits provider/resource/variable/output blocks, resolves edge references via `_referenceMappings`, extracts `IsVariable` properties, and handles containment. This design extends it:

- **File separation** — split current `main.tf` into `main.tf` (resources), `variables.tf`, `outputs.tf`, `providers.tf` (provider + `required_providers`), and `terraform.tf` (settings + optional backend). (AC 7.2, 7.10)
- **depends_on emission** — for edges typed as a non-reference dependency, emit `depends_on = [<type>.<name>]`. (AC 7.4)
- **Sensitive extraction** — properties marked sensitive in schema become `variable "..." { sensitive = true }` with no literal value. (AC 7.5, 27.2)
- **Injection-safe encoding** — all user string values pass through `EscapeHclString` (already present) and identifier validation; values can never introduce new blocks/attributes. (AC 27.1)
- **`terraform fmt` equivalence** — a `TerraformFormatter` normalizes indentation/alignment so output equals `terraform fmt`. (AC 7.6)
- **Module packaging** — optional mode wraps the design as a reusable module with declared `variable`/`output`. (AC 7.9)
- **Partial generation** — nodes with unresolved required properties still generate; warnings identify each. (AC 7.11, already partially implemented via `ValidateNodeConfig`)

```csharp
public interface IHclGenerator // extended
{
    GeneratedTerraformResult Generate(List<DesignNode> nodes, List<DesignEdge> edges);
    GeneratedTerraformResult Generate(List<DesignNode> nodes, List<DesignEdge> edges, HclGenerationOptions options);
    string GenerateForNode(DesignNode node, List<DesignEdge> edges, List<DesignNode> allNodes); // per-resource view (AC 7.8)
}

public record HclGenerationOptions(
    bool AsModule = false,
    BackendConfig? Backend = null,
    bool SeparateFiles = true);
```

### Terraform Import / Round-Trip (Server) — new `ITerraformImporter`

Responsible for Requirement 8. Parses HCL into an intermediate config model, maps each `resource` block to a `DesignNode`, maps interpolations and `depends_on` to `DesignEdge`s, and preserves unrecognized resource types as generic nodes.

```csharp
public interface ITerraformImporter
{
    ImportResult Import(string hcl);                 // AC 8.1–8.5
    string PrettyPrint(List<DesignNode> nodes, List<DesignEdge> edges); // canonical HCL (AC 8.8)
}

public record ImportResult(
    List<DesignNode> Nodes,
    List<DesignEdge> Edges,
    List<ImportWarning> Warnings,   // e.g. unrecognized types
    ParseError? Error);             // non-null aborts import (AC 8.5)
```

The **round-trip guarantee** (AC 8.6) is the central correctness property: `Import(Generate(design)) ≡ design` for designs composed only of recognized resource types, where equivalence is structural (node set by terraform-name + type + normalized config, edge set by source/target/type).

### Component & Library Service (Server) — new `IComponentLibraryService`

Responsible for Requirement 11.

```csharp
public interface IComponentLibraryService
{
    Task<Component> CreateComponentAsync(Guid designId, IReadOnlyList<Guid> nodeIds, string name, CancellationToken ct);
    Task<ComponentInstance> PlaceInstanceAsync(Guid designId, Guid componentId, WorldPoint at, CancellationToken ct);
    Task PropagateUpdateAsync(Guid componentId, ComponentDefinition updated, CancellationToken ct); // skips overridden props (AC 11.3)
    Task ResetOverridesAsync(Guid instanceId, CancellationToken ct);   // AC 11.5, idempotence AC 11.10
    Task<LibraryVersion> PublishAsync(Guid componentId, LibraryScope scope, CancellationToken ct); // AC 11.7
    Task NotifyConsumersAsync(Guid libraryVersionId, CancellationToken ct); // AC 11.8 via outbox/notifications
}
```

An **Instance** stores only its `Overrides` (a sparse property map); effective config = component definition config merged with overrides. Reset removes overrides so effective config equals a freshly placed instance of the same version.

### Branch & Merge Service (Server) — new `IBranchMergeService`

Responsible for Requirement 15.

```csharp
public interface IBranchMergeService
{
    Task<DesignBranch> CreateBranchAsync(Guid designId, Guid sourceVersionId, string name, CancellationToken ct);
    DiffResult Diff(DesignSnapshot left, DesignSnapshot right); // added/removed/changed nodes (AC 15.3)
    MergePreview PreviewMerge(DesignSnapshot baseSnap, DesignSnapshot ours, DesignSnapshot theirs); // three-way, lists conflicts
    Task<DesignVersion> CompleteMergeAsync(Guid targetId, MergeResolution resolution, CancellationToken ct); // blocks on unresolved (AC 15.5)
}
```

Merge is a three-way merge over node/edge sets keyed by stable node id. A node changed on both sides with differing configs is a conflict; completion is blocked until every conflict is resolved, then a `DesignVersion` is recorded on the target.

### Collaboration Service & CollabBridge (Server)

Responsible for Requirements 12, 24. `CollabBridge` mirrors the existing `TerminalBridge`/`WebSocketStream` pattern: authenticate the WebSocket, authorize ≥ commenter access to the Design and same-org membership, then relay CRDT ops and presence via Redis pub/sub. Presence records live in a Redis hash with per-member TTL; a heartbeat refreshes TTL, and expiry (or explicit leave) removes presence within 5 seconds.

```csharp
public interface ICollaborationService
{
    Task<CollabSession> JoinAsync(Guid designId, Guid userId, CancellationToken ct); // authz + presence
    Task LeaveAsync(Guid designId, Guid userId, CancellationToken ct);
    Task BroadcastOpAsync(Guid designId, ReadOnlyMemory<byte> crdtUpdate, CancellationToken ct);
    Task<IReadOnlyList<PresenceRecord>> GetPresenceAsync(Guid designId, CancellationToken ct);
}
```

### Plugin Registry & Sandbox (Client + Server)

Responsible for Requirement 16 and safety Requirement 27.5/27.6. Plugins run in a **sandboxed iframe/Worker** with `postMessage` as the only channel; no direct network, storage, or outer-DOM access. A capability broker mediates every request against the plugin's granted permissions; denied attempts are audited. Execution has a time budget; violation terminates the current plugin operation without affecting the rest of the Studio.

```csharp
public interface IPluginRegistryService
{
    Task<PluginInstallation> InstallForOrgAsync(Guid orgId, string marketplaceId, CancellationToken ct); // AC 16.7
    Task UninstallAsync(Guid installationId, CancellationToken ct);                                        // AC 16.8
    Task<IReadOnlyList<PluginInstallation>> ListForOrgAsync(Guid orgId, CancellationToken ct);
}
```

### Studio Design Service (Server) — `IStudioDesignService`

The orchestration hub that supersedes `IInfraDesignerService` while preserving its method contracts. Adds: viewport-aware save, versioning/restore, autosave semantics, quota enforcement, share links, comments/review, layout, and export orchestration (workspace/VCS/archive/image/account-scan/state-import). It applies RLS-scoped repository access and writes audit + telemetry.

### Frontend Panels & Command System

Responsible for Requirements 4, 9, 10, 13, 14, 18, 19, 25, 26. Reuses existing `ServicePalette`, `PropertiesPanel`, `AwsResourceNode`, `CostEstimationPanel`, `PolicyCheckPanel`, `ThemeProvider`. New: `CommandPalette`, `CommentsPanel`, `VersionHistoryPanel`, `MinimapPanel`, `ContextMenu`, design-token theming, localization via an i18n message catalog, and accessibility affordances (keyboard operation, accessible node names, focus indicators, field/error association).

---

## Data Models

All Studio entities carry `OrganizationId` and are protected by RLS. Existing `InfraDesign`, `DesignNode`, `DesignEdge` are unchanged; new entities reference them.

### Existing (unchanged, reused)

```csharp
// InfraDesign { Id, OrganizationId, WorkspaceId?, CreatedBy, Name, Description?, CanvasJson, ThumbnailUrl?, Status, timestamps, Nodes[], Edges[] }
// DesignNode  { Id, DesignId, ResourceType, Label, TerraformName, Position, Size, ConfigJson, ParentNodeId?, timestamps }
// DesignEdge  { Id, DesignId, SourceNodeId, TargetNodeId, EdgeType, Label?, ConfigJson?, timestamps }
```

`DesignNode` gains additive semantics via `ConfigJson`/canvas state for z-order and unrecognized-import raw config; `DesignEdge.EdgeType` distinguishes `reference` vs dependency for `depends_on`.

### New Entities

```csharp
public class Component {
    public Guid Id; public Guid OrganizationId; public Guid? SourceDesignId;
    public string Name; public string DefinitionJson; // nodes+edges+config template
    public List<ComponentVariant> Variants = new();
    public DateTime CreatedAt; public DateTime UpdatedAt;
}

public class ComponentInstance {
    public Guid Id; public Guid OrganizationId; public Guid DesignId;
    public Guid ComponentId; public Guid LibraryVersionId;   // pinned version
    public string OverridesJson = "{}";                       // sparse overrides (AC 11.4)
    public string? SelectedVariant;
    public double PositionX; public double PositionY;
}

public class Library {
    public Guid Id; public Guid OrganizationId; public LibraryScope Scope; // Team | Organization
    public Guid? TeamId; public string Name;
}

public class LibraryVersion {
    public Guid Id; public Guid LibraryId; public Guid ComponentId;
    public string SemVer; public string SnapshotJson; public DateTime PublishedAt; public Guid PublishedBy;
}

public class DesignVersion {
    public Guid Id; public Guid OrganizationId; public Guid DesignId; public Guid? BranchId;
    public string? Label; public bool IsAutosave;
    public string SnapshotJson;   // full nodes+edges+canvas at capture (AC 14.6 fidelity)
    public Guid CreatedBy; public DateTime CreatedAt;
}

public class DesignBranch {
    public Guid Id; public Guid OrganizationId; public Guid DesignId;
    public string Name; public Guid SourceVersionId; public Guid HeadVersionId;
    public DateTime CreatedAt;
}

public class DesignComment {
    public Guid Id; public Guid OrganizationId; public Guid DesignId;
    public Guid? AnchorNodeId; public double? AnchorX; public double? AnchorY;
    public Guid AuthorId; public string Body; public bool Resolved;
    public List<CommentReply> Replies = new(); public DateTime CreatedAt;
}

public class DesignCollaborator {
    public Guid Id; public Guid OrganizationId; public Guid DesignId;
    public Guid UserId; public DesignRole Role; // Viewer | Commenter | Editor | Admin
}

public class ShareLink {
    public Guid Id; public Guid OrganizationId; public Guid DesignId;
    public string Token;              // unguessable (AC 27.3)
    public DesignRole Role; public bool PublicReadOnly;
    public DateTime? ExpiresAt; public bool Revoked; public Guid CreatedBy;
}

public class PluginInstallation {
    public Guid Id; public Guid OrganizationId; public string MarketplaceId;
    public string Name; public string GrantedCapabilitiesJson; public DateTime InstalledAt;
}

public class ReviewState { // embedded on design or separate row
    public Guid DesignId; public ReviewStatus Status; // None|InReview|Approved|ChangesRequested
    public List<Guid> RequestedReviewers = new(); public List<Guid> Approvals = new();
}

public class PlanQuota {
    public Guid OrganizationId; public int MaxDesigns; public int MaxCollaboratorsPerDesign;
    public int MaxPlugins; public int MaxLibraryVersions; public int MaxNodesPerDesign;
}
```

### Presence (Redis, ephemeral)

```
Key: presence:design:{designId}  (Redis hash, per-field TTL via heartbeat)
Field: {userId} -> { cursor:{x,y}, selection:[nodeIds], followTarget?, color, displayName, ts }
Channel: design:{designId}:ops  (pub/sub for CRDT updates)
```

### Canonical Serialized Canvas (`CanvasJson`)

```jsonc
{
  "viewport": { "x": 0, "y": 0, "zoom": 1 },
  "background": "dots", "gridSpacing": 16, "showRulers": false, "snapToGrid": true,
  "zOrder": ["nodeId1", "nodeId2"],
  "groups": { "regionId": { "label": "us-east-1a", "nodeIds": [] } },
  "locks": {}                       // additive; ignored by legacy designer
}
```

### Persistence & Migrations

New tables follow existing EF Core conventions (snake_case columns, `HasColumnName`, org-scoped RLS policies added in a new migration mirroring `EnableRowLevelSecurity`). Design deletion cascades to nodes, edges, versions, branches, comments, instances, and collaborators in a single transaction so no orphans remain (AC 23.6).

---

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

The following properties are derived from the acceptance-criteria prework. Redundant criteria have been consolidated (e.g., all CRDT convergence criteria into one confluence property, all import-mapping criteria into one round-trip property). Each property is universally quantified and traces to the requirements it validates. Properties whose primary subject is external I/O, timing, or pure rendering are covered by integration/example tests in the Testing Strategy instead.

### Viewport and Navigation

### Property 1: Zoom keeps the pointed-at point stationary and stays in range

*For any* node set, viewport, pointer position, and zoom delta, applying zoom-toward-pointer keeps the world point under the pointer unchanged (within floating-point tolerance) and the resulting zoom is always within [0.1, 4.0].

**Validates: Requirements 1.3, 1.4**

### Property 2: Fit-to-view and zoom-to-selection enclose targets with margin

*For any* non-empty set of node bounds, the viewport produced by fit-to-view (over all nodes) or zoom-to-selection (over selected nodes) places every target node fully inside the viewport with at least a 40-unit margin, and the resulting zoom is within [0.1, 4.0].

**Validates: Requirements 1.6, 1.7**

### Arrangement and Snapping

### Property 3: Grid snapping yields the nearest grid multiple

*For any* position and positive grid spacing, the snapped coordinate is an integer multiple of the spacing and is no farther than spacing/2 from the input coordinate.

**Validates: Requirements 2.1**

### Property 4: Nudge moves selection by exactly the nudge amount on one axis

*For any* selection and arrow direction, a nudge moves every selected node by exactly 1 unit (10 units with the large-nudge modifier) along the direction's axis and leaves the other axis unchanged.

**Validates: Requirements 2.5, 2.6**

### Property 5: Alignment makes the selected coordinate equal across the selection

*For any* selection of two or more nodes and any alignment command, after alignment all selected nodes share the same aligned coordinate (e.g., align-left equalizes min-x; center-horizontal equalizes center-x).

**Validates: Requirements 2.7**

### Property 6: Distribution produces equal gaps and preserves endpoints

*For any* selection of three or more nodes and a distribute axis, after distribution the gaps between consecutive nodes along that axis are equal (within tolerance) and the two extreme nodes keep their original positions.

**Validates: Requirements 2.8**

### Property 7: Z-order operations are order-preserving permutations

*For any* z-order of nodes and any selection, bring-to-front / send-to-back / bring-forward / send-backward produce a permutation of the original ordering in which the selected nodes are moved as specified and all non-selected nodes retain their relative order.

**Validates: Requirements 2.9**

### Selection

### Property 8: Selection operations match their set definitions

*For any* node set, marquee rectangle, and modifier state, the resulting selection equals: the set of nodes intersecting the rectangle (replace), the union with the prior selection (additive marquee), the toggled membership of a clicked node (additive click), every node (select-all), or the empty set (escape / empty-canvas click).

**Validates: Requirements 3.1, 3.2, 3.3, 3.4, 3.5, 3.6, 3.7**

### Palette

### Property 9: Palette search returns exactly the case-insensitive matches

*For any* schema catalog and query string, the filtered list contains exactly those resource types whose display name, resource type, or category contains the query, compared case-insensitively.

**Validates: Requirements 4.2**

### Property 10: Placed nodes have unique valid names and schema defaults

*For any* existing design and any sequence of node placements (drag or keyboard), every resulting node's Terraform resource name is unique within the design and matches the pattern `^[a-z][a-z0-9_]*$`, and each new node's configuration is initialized to its schema-defined default values.

**Validates: Requirements 4.4, 4.5, 23.4**

### Property 11: Recents is a bounded, deduplicated, recency-ordered list

*For any* sequence of resource-type placements, the Recents list contains no duplicates, has length at most 12, and is ordered from most to least recently used.

**Validates: Requirements 4.8**

### Nodes, Edges, and Connections

### Property 12: Edge creation obeys allowance, uniqueness, and no self-loops

*For any* pair of nodes and an attempted connection, an edge is created if and only if the target resource type is in the source type's allowed edge targets, the source and target differ, and no edge of the same type already exists between them; otherwise the connection is rejected and existing edges are retained. When created, the edge's type is derived deterministically from the source/target resource-type relationship.

**Validates: Requirements 5.3, 5.4, 5.5, 5.6, 5.7**

### Property 13: Deletion preserves graph consistency

*For any* design graph, deleting a node removes exactly the edges incident to that node and leaves all other nodes and edges intact, and deleting an edge leaves both of its endpoint nodes present; no dangling edge (referencing a missing node) ever remains.

**Validates: Requirements 5.8, 5.9**

### Containers and Nesting

### Property 14: Containment structure stays consistent and acyclic

*For any* design with container nodes, dropping a node inside a container sets that container as its parent, dragging a node outside its container clears the parent, moving a container translates every descendant by the same delta (preserving each child's relative offset), and any parenting operation that would create a cycle is rejected so the containment graph remains acyclic.

**Validates: Requirements 6.2, 6.3, 6.4, 6.5**

### Property 15: Container deletion cascades or reassigns consistently

*For any* container node, cascade deletion removes the container and all of its descendants together with their edges, while non-cascade deletion removes only the container and reassigns each direct child to the container's parent (or to no parent if the container had none).

**Validates: Requirements 6.6, 6.7**

### Terraform Generation

### Property 16: Generation emits one resource block per node with correct references

*For any* design of recognized resource types, generation emits exactly one resource block per node; every edge representing a reference emits a Terraform interpolation (`<type>.<name>.<attr>`) from the referencing resource rather than a literal value; and every dependency-only edge emits a corresponding `depends_on` entry.

**Validates: Requirements 7.1, 7.3, 7.4**

### Property 17: Sensitive properties become sensitive variables, never literals

*For any* design, each property marked sensitive by its Resource Schema is emitted as an input variable declared `sensitive = true`, and its literal value never appears in any generated resource block.

**Validates: Requirements 7.5, 27.2**

### Property 18: Generated output is `terraform fmt`-stable

*For any* design, the generated Terraform is idempotent under formatting: formatting the generated output again produces byte-identical output (i.e., generation already yields canonical `terraform fmt` form).

**Validates: Requirements 7.6, 8.8**

### Property 19: Partial generation preserves valid nodes and warns on unresolved

*For any* design containing nodes with unresolved required properties, generation still emits blocks for all other nodes and returns a warning identifying each node that has unresolved required properties.

**Validates: Requirements 7.11**

### Property 20: Per-resource view matches the full generation

*For any* design and any node in it, the per-resource HCL view for that node is identical to that node's block within the full generated output.

**Validates: Requirements 7.8**

### Terraform Import and Round-Trip

### Property 21: Generate-then-import round-trips to an equivalent design

*For any* design composed solely of recognized resource types, importing the HCL produced by generation yields a design whose nodes (by resource type, Terraform name, and normalized configuration) and edges (by source, target, and edge type) are equivalent to the original.

**Validates: Requirements 8.1, 8.2, 8.3, 8.6**

### Property 22: Unrecognized resource types import as raw-preserving generic nodes

*For any* valid HCL containing resource types without a matching Resource Schema, import creates a generic node marked unrecognized that preserves the block's raw configuration.

**Validates: Requirements 8.4**

### Property 23: Invalid HCL aborts import with no partial state

*For any* syntactically invalid HCL, import returns a parse error identifying the failure location and produces no nodes or edges.

**Validates: Requirements 8.5**

### Validation

### Property 24: Schema validation reports exactly the missing-required and rule-violating properties

*For any* design, validation reports an error for exactly each required property that is unset and each property value that fails its validation rule, and no error for satisfied properties.

**Validates: Requirements 9.1**

### Property 25: Node validation status matches its diagnostics

*For any* validation result, a node is marked invalid if and only if it has at least one error, and marked warned if and only if it has warnings but no errors.

**Validates: Requirements 9.3**

### Resource Property Forms

### Property 26: Enum controls reject non-member values and reference controls filter by type

*For any* property with an enumerated allowed set, a value outside the set is rejected; and *for any* reference property, the selectable options are exactly the Canvas nodes whose resource type matches the referenced type.

**Validates: Requirements 10.3, 10.9**

### Property 27: Repeatable blocks add/remove round-trip

*For any* repeatable-block property state, adding a block instance and then removing it restores the property to its original state.

**Validates: Requirements 10.8**

### Components and Libraries

### Property 28: Component updates propagate only to non-overridden properties

*For any* component and its instances, after propagating a definition change each instance's non-overridden properties equal the new definition values while every overridden property retains its local value and the component definition itself is unchanged by instance edits.

**Validates: Requirements 11.3, 11.4**

### Property 29: Reset overrides yields a freshly-placed instance (idempotence)

*For any* instance with arbitrary overrides and after any component update, invoking reset-overrides produces a configuration equivalent to a freshly placed instance of the same component version, and reset is idempotent (a second reset changes nothing).

**Validates: Requirements 11.5, 11.10**

### Collaboration

### Property 30: Concurrent editing converges deterministically (confluence)

*For any* two sets of concurrent editing operations applied in any interleaving or delivery order (including operations buffered offline and replayed on reconnect), all replicas converge to identical final Design state; concurrent edits to different properties of the same node are both preserved, and concurrent edits to the same property converge to a single deterministic value.

**Validates: Requirements 12.4, 12.5, 12.8, 24.4, 24.5**

### Property 31: Follow mode matches the followed viewport

*For any* sequence of viewport changes by a followed participant, while Follow Mode is active the follower's viewport equals the followed participant's viewport, and the coupling stops when Follow Mode is deactivated.

**Validates: Requirements 12.6**

### Property 32: Locked nodes reject edits from non-owners

*For any* node lock, a modification to the locked node's position or configuration is accepted if and only if it originates from the lock owner (or the node is unlocked); all other participants' modifications are rejected while the lock is held.

**Validates: Requirements 12.7**

### Comments and Review

### Property 33: Replies are chronological and resolve/reopen round-trips

*For any* comment thread, appended replies appear in chronological order, and resolving then reopening a thread restores it to its original unresolved state with its marker visible again.

**Validates: Requirements 13.2, 13.4, 13.5**

### Property 34: Review state follows the reviewer approval rules

*For any* set of requested reviewers and any sequence of approvals and change-requests, the Design's review state is approved if and only if every requested reviewer has approved, is changes-requested if any reviewer has requested changes, and is in-review after submission otherwise.

**Validates: Requirements 13.6, 13.7, 13.8**

### Versioning and History

### Property 35: Snapshot fidelity — restore then generate equals generate from snapshot

*For any* recorded Version, restoring that Version and then generating HCL produces output equivalent to generating HCL directly from the Version's captured snapshot.

**Validates: Requirements 14.6**

### Property 36: Version history is reverse-chronological

*For any* set of recorded Versions, the version history lists them ordered strictly from newest to oldest by capture time.

**Validates: Requirements 14.4**

### Branching and Merge

### Property 37: Branch edits are isolated

*For any* Design and Branch created from it, editing the Branch leaves the source Design's state and every sibling Branch's state unchanged.

**Validates: Requirements 15.1, 15.2**

### Property 38: Diff partitions nodes into added, removed, changed, and unchanged

*For any* two snapshots, the visual diff classifies each node id in the union of both snapshots into exactly one of added (only in right), removed (only in left), changed (in both with differing config), or unchanged (in both with equal config), and these sets partition the union.

**Validates: Requirements 15.3**

### Property 39: Merge combines non-conflicts, flags conflicts, and blocks until resolved

*For any* three-way merge input (base, ours, theirs), non-conflicting changes from both sides are combined, a node changed differently on both sides is reported as a conflict, and completing the merge is impossible while any conflict remains unresolved; once resolved, the target contains the resolved values.

**Validates: Requirements 15.4, 15.5, 15.6**

### Undo and Redo

### Property 40: Undo restores the prior state (round-trip)

*For any* editing operation applied to a Design, invoking undo restores the Design to a state equivalent to the state before the operation, and the undo history retains at least the 50 most recent operations.

**Validates: Requirements 20.1, 20.2, 20.5, 20.6**

### Property 41: A new operation after undo clears the redo history

*For any* sequence with one or more undos followed by a new editing operation, the redo history becomes empty, and redo (before any new operation) reapplies the most recently undone operation.

**Validates: Requirements 20.3, 20.4**

### Property 42: Collaborative undo is scoped to the acting participant

*For any* interleaving of two participants' operations, one participant's undo reverts only that participant's own most recent operation and never reverts the other participant's operations.

**Validates: Requirements 20.7**

### Permissions and Sharing

### Property 43: Org isolation hides cross-organization designs

*For any* request for a resource, access is granted only when the requester's organization owns the resource; a request for a resource in another organization behaves as though the resource does not exist and discloses nothing about it.

**Validates: Requirements 21.1, 21.2**

### Property 44: Role capabilities follow the viewer < commenter < editor < admin lattice

*For any* Design role and action, the action is permitted if and only if the role's level meets or exceeds the action's required level (view/export at viewer; comment at commenter; edit nodes/edges at editor; sharing and role assignment at admin), and higher roles subsume all capabilities of lower roles.

**Validates: Requirements 21.3, 21.4, 21.5, 21.6, 21.7**

### Property 45: Share-link access matches its token, revocation, expiry, and role

*For any* Share Link and access attempt, access is granted if and only if the presented token matches, the link is not revoked, and (if an expiry is set) the current time is before expiry; a granted link confers exactly its configured role, and a public read-only link confers view access only without edit or comment.

**Validates: Requirements 21.8, 21.9, 21.10, 21.11, 27.3, 27.4**

### Quotas and Observability

### Property 46: Quota enforcement rejects exactly the actions that exceed a limit

*For any* current resource count, plan quota, and requested action, the action is rejected if and only if it would push the count above the limit, and rejection identifies which limit was reached.

**Validates: Requirements 22.6, 25.1, 25.2**

### Property 47: Telemetry never contains secret values

*For any* telemetry event emitted for a design containing secret or credential property values, the event payload contains none of those secret values.

**Validates: Requirements 25.4**

### Layout

### Property 48: Auto-layout changes only positions

*For any* design, auto-layout leaves every node's configuration and the entire edge set unchanged, altering only node positions, and positions each child node within the bounds of its parent container.

**Validates: Requirements 18.2, 18.6**

### Security

### Property 49: Generation is injection-safe

*For any* configuration whose values contain HCL metacharacters (quotes, braces, interpolation syntax, newlines), the generated Terraform parses to a structure with exactly the block and attribute shape implied by the design — user-provided values can never introduce additional blocks or attributes.

**Validates: Requirements 27.1, 27.5**

### Property 50: Plugin capabilities are least-privilege

*For any* plugin and capability request, the capability is granted if and only if it is explicitly present in that plugin's granted permission set; all other requests are denied (and recorded).

**Validates: Requirements 16.5, 27.6**

### Persistence

### Property 51: Save-then-load round-trips a design

*For any* design (including designs written in the legacy `canvasJson`/`DesignNode`/`DesignEdge` form), saving and then loading it yields nodes, edges, and canvas state equivalent to the original.

**Validates: Requirements 23.1, 23.3, 23.5, 23.7**

### Property 52: Design deletion leaves no orphans

*For any* design with associated nodes, edges, versions, branches, comments, and instances, deleting the design removes all of those associated records so that no record referencing the deleted design remains.

**Validates: Requirements 23.6**

### Accessibility

### Property 53: Node accessible names convey label and type

*For any* node, its assigned accessible name contains both the node's resource label and its resource type.

**Validates: Requirements 26.2**

### Property 54: Theme token contrast meets 4.5:1

*For any* text/background Design Token pairing used by the Studio, the computed contrast ratio is at least 4.5:1 in both the light and dark themes.

**Validates: Requirements 26.4**

---

## Error Handling

The Studio follows the platform's established error conventions: controllers translate domain/validation exceptions into structured responses (`{ error, detail? }`) with appropriate status codes (as `InfraDesignerController` already does), the frontend surfaces user-facing messages without stack traces, and all backend failures are logged with correlation.

### Categories and Strategies

| Category | Examples | Handling |
|----------|----------|----------|
| Validation errors | Missing required property, invalid CIDR, duplicate Terraform name, disallowed edge | Return per-node/per-field diagnostics; mark nodes invalid/warned (AC 9.3); associate messages with fields for a11y (AC 26.5). Never block generation of valid nodes (AC 7.11). |
| Import parse failures | Malformed HCL | Abort import, return located `ParseError`, produce no partial state (AC 8.5, Property 23). |
| Authorization failures | Cross-org access, insufficient role, invalid/expired/revoked share link | Cross-org returns 404 (no disclosure, AC 21.2); role failures return 403; share-link failures deny access (AC 21.10, 21.11, 27.4). |
| Quota exceeded | Too many designs/nodes/plugins/library versions | Reject with a message naming the limit and how to raise it (AC 22.6, 25.1, 25.2). |
| Realtime disruption | WebSocket drop, Redis unavailable | Client continues editing locally and queues ops; reconcile losslessly on reconnect (AC 12.8, 24.5). Presence expires via TTL within 5s (AC 12.9, 24.3). |
| Transient backend failure | Autosave failure, validation service unavailable | Retain unsaved changes locally, show non-blocking indicator, retry next interval (AC 14.7); keep last known validation state and inform the user (AC 9.6). |
| External service failure | Infracost, OPA, terraform validate, VCS export | Degrade gracefully; report status. Async VCS export reports completion when finished (AC 17.8). Export overwrite conflicts abort and report conflicting files (AC 17.7). |
| Plugin faults | Unhandled error, timeout, permission violation | Terminate the plugin's current operation, keep the Studio responsive (AC 16.6); deny out-of-permission operations and audit them (AC 16.5, 27.6). |
| Generation safety | Adversarial property values | Encode/escape so structure cannot be altered (AC 27.1, Property 49); never emit secret literals (AC 27.2, Property 17). |
| Unexpected server errors | Unhandled exceptions | Return generic 500 `{ error }` without internal stack traces (AC 25.6); log full detail server-side. |

### Concurrency and Consistency

- **CRDT convergence** is the primary defense against edit conflicts; the server relays and persists but never arbitrates merges, avoiding lost updates (AC 12.4, 12.5).
- **Autosave/persistence** is decoupled from realtime and debounced (≤1 persistence/5s, ≤1 generation/500ms) to bound load under continuous editing (AC 22.5).
- **Atomic deletion** of a design and its dependents runs in a single transaction to prevent orphans (AC 23.6).

---

## Testing Strategy

The Studio uses a **dual testing approach**: property-based tests for universal correctness and example/integration tests for specific behaviors, external services, and rendering.

### Property-Based Testing

Property-based tests validate the 54 correctness properties above. PBT is appropriate here because the core logic — viewport math, snapping/alignment/distribution, selection set algebra, graph edge/containment operations, HCL generation and import round-trips, CRDT convergence, undo/redo, component override resolution, diff/merge, access-decision predicates, and injection safety — consists of pure functions and deterministic state transitions over large input spaces.

**Libraries (do not implement PBT from scratch):**
- **Frontend / TypeScript** (canvas math, snapping, selection, CRDT ops, undo/redo, palette filter, access predicates): `fast-check` with Vitest.
- **Backend / .NET** (HCL generation, import/round-trip, validation, component/override, diff/merge, quotas, injection safety, persistence round-trip): `FsCheck` (with xUnit), matching the existing test stack.

**Requirements for every property test:**
- Minimum **100 iterations** per property.
- Tag each test with a comment referencing its design property in the form: `Feature: visual-infra-studio, Property {number}: {property_text}`.
- Implement each correctness property as a **single** property-based test with custom generators.

**Key generators:**
- `genDesign` — random recognized-type nodes with schema-valid configs, containment trees (acyclic), and valid edges; used by generation, import round-trip, layout, persistence, undo/redo.
- `genAdversarialConfig` — property values seeded with quotes, `${...}`, braces, and newlines for injection tests (Property 49).
- `genOpStreams` — pairs of concurrent CRDT operation sequences with random interleavings for confluence (Property 30, 42).
- `genViewport` / `genBounds` — viewport, pointer, and node-bounds for viewport math (Properties 1, 2).
- `genRoleAction`, `genShareLink`, `genOrgResource` — for access-decision properties (Properties 43, 44, 45).

**Example property test shape (TypeScript / fast-check):**

```typescript
import fc from 'fast-check';
// Feature: visual-infra-studio, Property 3: Grid snapping yields the nearest grid multiple
test('snap yields nearest grid multiple', () => {
  fc.assert(fc.property(fc.double({ min: -1e6, max: 1e6 }), fc.integer({ min: 1, max: 512 }),
    (pos, spacing) => {
      const snapped = snapToGrid(pos, spacing);
      expect(snapped % spacing).toBeCloseTo(0);
      expect(Math.abs(snapped - pos)).toBeLessThanOrEqual(spacing / 2 + 1e-6);
    }), { numRuns: 100 });
});
```

### Unit / Example Tests

Focused examples for behavior that is not universally quantified:
- Viewport restore-or-fit branch (AC 1.13), import replace/merge prompt (AC 8.7), blueprint population (AC 11.9), variant switching (AC 11.6).
- Command dispatch, context menus, theming application, empty/loading states, error-message formatting without stack traces (Req 19, 25.5, 25.6).
- Debounce timing for live preview and autosave (AC 7.7, 14.1) via fake timers.
- Audit-entry emission per mutating action (AC 25.3) — assert an entry with actor/action/target/org/timestamp is written for each action type.

### Integration Tests (1–3 representative cases each)

For external services and infrastructure, where behavior does not vary meaningfully with input:
- `terraform validate` integration and surfacing of errors on nodes (AC 9.2).
- Cost estimation via Infracost (AC 9.4) and policy checks via OPA (AC 9.5).
- Provider-schema hot-update availability (AC 10.10).
- Export to workspace, VCS commit (async completion), archive, image, account-scan import, state import (Req 17), including overwrite-conflict abort (AC 17.7).
- Library publish + consumer notification via outbox (AC 11.7, 11.8).
- Realtime channel join/leave and presence TTL removal within 5s (AC 24.1–24.3, 12.9).
- Plugin sandbox isolation: network/storage/DOM denial and org-scoped availability (AC 16.4, 16.7).
- RLS enforcement at the database layer for cross-org access (AC 21.1) — complements Property 43's logic-level test.

### Performance Tests

Against the reference hardware profile (Req 22):
- ≥30 FPS during pan/zoom at 5000 nodes; interactive canvas within 3s on open; viewport virtualization renders only near-viewport nodes; single-property edit re-renders only the affected node and its edges. Measured with rendering benchmarks, not PBT.

### Accessibility Tests

- Automated axe checks and the existing `radixA11y` pattern for focus order, focus indicators, and field/error association (AC 26.1, 26.3, 26.5, 26.6).
- Property tests cover accessible-name derivation (Property 53) and token contrast (Property 54).
- Note: full WCAG conformance requires manual testing with assistive technologies and expert review, which automated tests cannot fully replace.

### End-to-End Tests

Extend the existing Playwright suite (`e2e/specs`) with Studio flows: create design, place and connect nodes, generate/preview HCL, invite a collaborator and co-edit, comment and review, branch and merge, and export — validating the integrated experience across client, API, and realtime channel.
