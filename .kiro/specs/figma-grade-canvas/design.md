# Design Document

## Overview

Figma-Grade Canvas turns the Visual Infra Studio canvas into a full design editor with **exact Figma feature parity**, while preserving the Studio's infrastructure-generation behavior. The central idea is a **unified Layer object model**: every object on the canvas — shapes, vectors, text, images, frames, groups, sections, connectors, and the existing infrastructure **resource nodes** — is a `Layer` in an ordered, nestable tree. All Figma-class capabilities (drawing, rich text, paints, effects, constraints, Auto Layout, styles, variables, components with properties/variants, prototyping, pages, masks, export, guides) operate over this Layer model. Terraform generation reads only the `resource` Layer subset, so adding design elements never affects generated code.

This design **extends** the `visual-infra-studio` design rather than replacing it. It reuses that feature's:

- **Canvas host & viewport** (React Flow / `@xyflow/react` viewport controller, minimap, rulers, background).
- **Collaboration CRDT** (Yjs document relayed over `CollabBridge` WebSocket + Redis pub/sub), **presence**, **follow**, **locks**, and **per-user undo** (`Y.UndoManager`).
- **Persistence** (`InfraDesign`/`DesignNode`/`DesignEdge`, `CanvasJson`, EF Core + PostgreSQL **RLS**, transactional outbox).
- **Permissions/sharing/quotas/audit/telemetry**, **command palette**, **theming**, **comments/review**, **versioning/branching**, and **Terraform generation/import**.

New subsystems introduced here: the **Scene Renderer** (high-object-count 2D rendering for vector/raster/text), the **Layer model & document**, the **Vector engine**, the **Text engine**, the **Paint/Effect model**, the **Layout engine** (constraints + Auto Layout), the **Style & Variable services**, the **extended Component model** (component properties/variants/instance-swap), the **Prototype engine & Present mode**, the **Export/Slice service**, the **Tool controller & contextual toolbar**, and **collaboration extensions** (cursor chat, reactions, spotlight).

### Design Goals

1. **Parity** — match Figma's editor capabilities across drawing, typography, styling, layout, components, variables, prototyping, pages, and export.
2. **Unification** — one Layer model for design objects and infrastructure resource nodes; one selection, arrangement, collaboration, and versioning story.
3. **Non-regression of infrastructure** — Terraform generation/import behavior is unchanged; design-only properties never alter generated HCL (Requirement 26).
4. **Compatibility** — load and save legacy designs; keep `/api/v1/studio/*` and `/api/v1/designer/*` working; store new data additively (Requirement 25.3, 25.4).
5. **Correctness by construction** — the deterministic core (tree ops, layout math, paint/effect ordering, transforms, variables/styles resolution, component override resolution, export naming, generation-invariance) is pure and property-tested.
6. **Scale & safety** — 5000-layer pages at ≥30 FPS via virtualization and granular re-render; sanitized SVG; validated media; org-scoped RLS and quotas.

### Scope Boundaries

Reused (not re-implemented): auth, org context, audit/notifications, workspace/VCS export plumbing, cost/policy/scanner, viewport controller, CRDT transport/presence, comment/review, version/branch/merge, share links, and HCL generator/importer. New: the Layer model and all design-editor subsystems above. Explicitly out of scope: AI/vision features (background removal, auto-content), FigJam-only widgets beyond stickies/sections/connectors, and video fills beyond a static poster frame (renderer-dependent, reported as a fallback).

---

## Architecture

### System Context

```mermaid
graph TB
    subgraph Client["Design Client (React + TS)"]
        Tools["Tool Controller<br/>(move/shape/pen/text/frame/slice…)"]
        Scene["Scene Renderer<br/>(vector/raster/text, virtualized)"]
        DocModel["Layer Document<br/>(tree over Yjs CRDT)"]
        Layout["Layout Engine<br/>(constraints + Auto Layout)"]
        Vector["Vector Engine<br/>(networks, booleans)"]
        TextEng["Text Engine<br/>(runs, shaping, fonts)"]
        StyleVar["Style + Variable Resolver"]
        Proto["Prototype Engine<br/>+ Present Mode"]
        Panels["Panels<br/>(layers, design, prototype, export)"]
        CollabX["Collab Extensions<br/>(cursor chat, reactions, spotlight)"]
    end

    subgraph Reused["Visual Infra Studio (reused)"]
        Viewport["Viewport Controller"]
        Crdt["CRDT Client + CollabBridge"]
        Cmd["Command Registry + Palette"]
        StudioApi["StudioController /api/v1/studio/*"]
        Gen["IHclGenerator / ITerraformImporter"]
    end

    subgraph API["TerraformValidation.Api / Application"]
        DesignCtrl["DesignDocumentController<br/>/api/v1/studio/designs/*"]
        StyleCtrl["StyleVariableController"]
        AssetCtrl["AssetController (images/fonts)"]
        ExportCtrl["ExportController (raster/vector)"]
        DocSvc["IDesignDocumentService"]
        StyleSvc["IStyleService / IVariableService"]
        CompSvc["IComponentLibraryService (extended)"]
        ProtoSvc["IPrototypeService"]
        ExportSvc["IExportRenderService"]
        AssetSvc["IAssetStorageService"]
    end

    subgraph Stores["Stores"]
        PG[("PostgreSQL<br/>RLS per org")]
        Blob[("Object storage<br/>images/fonts/exports")]
        Redis[("Redis<br/>presence + pub/sub")]
    end

    Tools --> DocModel
    Scene --> DocModel
    DocModel --> Layout & Vector & TextEng & StyleVar
    Proto --> DocModel
    CollabX --> Crdt
    DocModel <--> Crdt
    Scene --> Viewport
    Panels --> DesignCtrl & StyleCtrl & ExportCtrl
    Tools --> Cmd
    DesignCtrl --> DocSvc
    StyleCtrl --> StyleSvc
    AssetCtrl --> AssetSvc
    ExportCtrl --> ExportSvc
    DocSvc --> PG
    DocSvc --> Gen
    AssetSvc --> Blob
    ExportSvc --> Blob
    Crdt --> Redis
    DocSvc -. reads resource layers .-> Gen
```

### Layered Responsibilities

| Layer | New/Extended Elements | Responsibility |
|-------|----------------------|----------------|
| Domain | `Page`, `DesignLayer` (+ kind data), `PaintDef`, `EffectDef`, `ConstraintSet`, `AutoLayoutSpec`, `LayoutGridDef`, `DesignStyle`, `VariableCollection`, `DesignVariable`, `VariableMode`, `ComponentProperty`, `ComponentVariant` (extends), `Interaction`, `PrototypeFlow`, `Guide`, `ExportSetting`, `Slice` | Entities + invariants (acyclic tree, unique ids, alias acyclicity) |
| Application | `IDesignDocumentService`, `IStyleService`, `IVariableService`, `IPrototypeService`, `IExportRenderService`, `IAssetStorageService`, extended `IComponentLibraryService`, DTOs | Contracts + orchestration; generation-invariance guard |
| Infrastructure | `DesignDocumentRepository`, `StyleService`, `VariableService`, `SvgSanitizer`, `RasterRenderer`/`VectorExporter`, `AssetStorageService`, EF config + migration + RLS | Implementations |
| Api | `DesignDocumentController`, `StyleVariableController`, `AssetController`, `ExportController`; shares `StudioController` compat surface | HTTP surface |
| Client | Tool controller, Scene renderer, Layer document, Layout/Vector/Text engines, Style/Variable resolver, Prototype engine/Present mode, panels, collab extensions | Rendering + interaction |

### Rendering Pipeline

The Scene Renderer is a retained-mode 2D renderer that draws Layers back-to-front with viewport virtualization. It sits alongside the existing React Flow surface: React Flow continues to own **resource-node** interaction, handles, and edges (so infrastructure UX is unchanged), while the Scene Renderer draws the richer design Layers (shapes, vectors, text, images, frames, masks, effects). A single **Layer document** is the source of truth for both; a compositor orders resource-node rendering and design-layer rendering by the unified z-order.

```mermaid
sequenceDiagram
    participant Tool as Tool Controller
    participant Doc as Layer Document (CRDT)
    participant Layout as Layout Engine
    participant Scene as Scene Renderer
    Tool->>Doc: mutate (create/move/style Layer)
    Doc->>Doc: CRDT update (broadcast + undo)
    Doc->>Layout: recompute affected subtree (constraints/auto-layout)
    Layout-->>Doc: resolved geometry
    Doc->>Scene: invalidate affected Layers only
    Scene->>Scene: virtualize + paint near-viewport Layers
    Note over Doc,Scene: single-property edit re-renders only the layer + dependents
```

### Integration With the Collaboration CRDT

The Layer document is stored inside the **same Yjs document** the Studio already uses. Where the Studio holds `Y.Map` maps for nodes/edges/canvas, this feature adds:

- `layers: Y.Map<layerId, Y.Map>` — each Layer is a nested `Y.Map` (kind, name, parent, order, geometry, and property sub-maps for `fills`, `strokes`, `effects`, `text`, `vector`, `autoLayout`, `constraints`, `overrides`). Nested maps let concurrent edits to *different* properties merge losslessly and concurrent edits to the *same* property converge via Yjs LWW (Studio Property 30 extends to Layers).
- `pages: Y.Map<pageId, Y.Map>` — page metadata and ordered `layerIds` root list.
- `styles`, `variables`, `components`, `prototype` — document-scoped maps shared across pages.
- Ephemeral cursor-chat/reaction/spotlight events travel over the **presence/awareness** channel and are never committed to the document (Requirement 24.6).

Persistence snapshots the document to normalized rows (below) on autosave/manual save, exactly as the Studio does, and legacy `DesignNode`/`DesignEdge` rows remain the source of truth for generation.

### Backward Compatibility Strategy

- Legacy designs load by mapping each `DesignNode` to a `resource` Layer and each `DesignEdge` to connectivity; `CanvasJson` viewport/background is read as today. Absence of design-layer data yields a single default Page with resource Layers only.
- New design data serializes into additive tables and additive `CanvasJson` keys; the legacy designer ignores unknown keys and, on save, the server merges rather than overwrites design-only fields (Requirement 25.4) using a last-writer-wins merge keyed by Layer id with legacy writes limited to the resource subset.
- Generation continues to read the resource subset only (Requirement 26.1), so output is byte-identical to the Studio's for the same resources.

---

## Components and Interfaces

### Layer Document (Client)

Owns the unified tree and all mutations (Requirements 1, 25). Pure tree operations are isolated for testing.

```typescript
type LayerKind =
  | 'frame' | 'group' | 'section'
  | 'rectangle' | 'ellipse' | 'line' | 'polygon' | 'star'
  | 'vector' | 'text' | 'image'
  | 'connector' | 'sticky'
  | 'resource';                        // existing infra node

interface Transform { x: number; y: number; width: number; height: number; rotation: number; flipX: boolean; flipY: boolean; }

interface Layer {
  id: string; kind: LayerKind; name: string;
  parentId: string | null; order: number;      // z-order among siblings
  visible: boolean; locked: boolean;
  transform: Transform;
  opacity: number; blendMode: BlendMode;
  fills: Paint[]; strokes: Stroke[]; effects: Effect[];
  cornerRadii?: [number, number, number, number]; cornerSmoothing?: number;
  constraints?: ConstraintSet;                  // within a parent frame
  autoLayout?: AutoLayoutSpec;                  // frames only
  layoutGrids?: LayoutGridDef[];                // frames only
  clipContent?: boolean;                        // frames
  styleBindings?: Record<PropertyKey, string>;  // property -> styleId
  variableBindings?: Record<PropertyKey, string>; // property -> variableId
  data: VectorData | TextData | ImageData | ResourceData | ConnectorData | {}; // kind-specific
  exportSettings?: ExportSetting[];
  isMask?: boolean;
}

interface LayerTreeOps {
  group(ids: string[]): string;                 // returns new group id (Req 1.10)
  ungroup(groupId: string): string[];
  reparent(id: string, newParentId: string | null, index: number): void; // rejects cycles (Req 25.7)
  reorder(id: string, index: number): void;
  setVisible(id: string, v: boolean): void;     // cascades (Req 1.6)
  setLocked(id: string, v: boolean): void;
  searchByName(query: string): LayerMatch[];    // case-insensitive, ancestors retained (Req 1.9)
}
```

### Scene Renderer & Virtualization (Client)

Draws Layers with viewport culling and per-Layer memoization (Requirements 27.1–27.3). Uses a scene-graph render tree; a Layer edit invalidates only that Layer and its render-dependents (mask children, Auto Layout siblings, style/variable consumers).

### Vector Engine (Client)

Vector networks and boolean operations (Requirement 3). Pure geometry so it is property-testable.

```typescript
interface Anchor { x: number; y: number; inHandle?: Vec2; outHandle?: Vec2; mirror: 'none' | 'angle' | 'angleLength'; }
interface VectorData { anchors: Anchor[]; segments: [number, number][]; closed: boolean; }

interface VectorEngine {
  addAnchor(v: VectorData, at: Vec2, afterIndex: number): VectorData;
  removeAnchor(v: VectorData, index: number): VectorData;
  setMirror(v: VectorData, index: number, mode: Anchor['mirror']): VectorData; // constrains handles (Req 3.5)
  boolean(op: 'union'|'subtract'|'intersect'|'exclude', paths: VectorData[]): VectorData; // set semantics (Req 3.7)
  flatten(paths: VectorData[]): VectorData;
  outlineStroke(path: VectorData, stroke: Stroke): VectorData;
  contains(v: VectorData, p: Vec2): boolean;    // even-odd/nonzero fill test
}
```

### Text Engine (Client)

Rich text with runs, resize modes, and font fallback (Requirement 4).

```typescript
interface TextRun { start: number; end: number; font: FontRef; size: number; weight: number; italic: boolean; color: Paint; decoration?: 'underline'|'strikethrough'; }
interface TextData { characters: string; runs: TextRun[]; align: TextAlign; vAlign: VAlign; lineHeight: LineHeight; letterSpacing: number; paragraphSpacing: number; resize: 'auto-width'|'auto-height'|'fixed'; textCase: TextCase; list?: 'ordered'|'unordered'; truncate?: boolean; }

interface TextEngine {
  measure(t: TextData, maxWidth?: number): { width: number; height: number; lines: LineBox[] };
  applyRange(t: TextData, start: number, end: number, attrs: Partial<TextRun>): TextData; // normalizes runs (Req 4.4)
  transformCase(s: string, c: TextCase): string;
  resolveFont(font: FontRef): { resolved: FontRef; substituted: boolean }; // fallback (Req 4.8)
}
```

### Paint, Stroke, and Effect Model (Client + shared types)

Ordered paint/stroke/effect lists with visibility, opacity, and blend (Requirements 5, 6, 7).

```typescript
type Paint =
  | { type: 'solid'; color: RGBA; opacity: number; visible: boolean; blend: BlendMode }
  | { type: 'gradient'; gradient: 'linear'|'radial'|'angular'|'diamond'; stops: GradientStop[]; transform: GradientTransform; opacity: number; visible: boolean; blend: BlendMode }
  | { type: 'image'; imageRef: string; scaleMode: 'fill'|'fit'|'crop'|'tile'; tileScale?: number; opacity: number; visible: boolean; blend: BlendMode };

interface GradientStop { position: number; color: RGBA; } // position normalized to [0,1] (Req 5.3)
interface Stroke { paint: Paint; weight: number; perSide?: [number,number,number,number]; align: 'inside'|'center'|'outside'; dash?: { dash: number; gap: number; phase: number }; cap: Cap; join: Join; startDecoration?: EndDecoration; endDecoration?: EndDecoration; }
type Effect =
  | { type: 'drop-shadow'|'inner-shadow'; color: RGBA; x: number; y: number; blur: number; spread: number; visible: boolean }
  | { type: 'layer-blur'|'background-blur'; radius: number; visible: boolean };

// Pure helpers (property-tested): normalizeStops, compositeOrder, strokeOuterExtent(weight, align)
```

### Layout Engine (Client)

Constraints and Auto Layout (Requirements 9, 10). Deterministic geometry solver.

```typescript
interface ConstraintSet { horizontal: 'left'|'right'|'left-right'|'center'|'scale'; vertical: 'top'|'bottom'|'top-bottom'|'center'|'scale'; }
interface AutoLayoutSpec {
  direction: 'horizontal'|'vertical'; spacing: number;
  padding: [number, number, number, number];          // t,r,b,l
  primaryAlign: 'start'|'center'|'end'|'space-between';
  counterAlign: 'start'|'center'|'end'|'baseline';
  wrap: boolean; rowSpacing?: number;
  sizing: { primary: SizeMode; counter: SizeMode };    // hug/fixed/fill on the frame
}
type SizeMode = 'fixed'|'hug'|'fill';

interface LayoutEngine {
  applyConstraints(parentBefore: Rect, parentAfter: Rect, child: Layer): Transform;   // Req 9.4
  layoutAutoLayout(frame: Layer, children: Layer[]): Map<string, Transform>;          // Req 10.*
  gridLines(frame: Rect, grid: LayoutGridDef): number[];                              // Req 9.5
}
```

### Style & Variable Services (Client resolver + Server persistence)

Styles bind Layer properties to named definitions; Variables resolve per Mode with aliasing (Requirements 16, 17).

```csharp
public interface IStyleService {
    Task<DesignStyle> CreateAsync(Guid designId, StyleKind kind, string name, string definitionJson, CancellationToken ct);
    Task UpdateAsync(Guid styleId, string definitionJson, CancellationToken ct);   // propagates to bound layers (Req 16.3)
}
public interface IVariableService {
    Task<VariableCollection> CreateCollectionAsync(Guid designId, string name, IReadOnlyList<string> modes, CancellationToken ct);
    Task<DesignVariable> SetValueAsync(Guid variableId, string modeId, VariableValue value, CancellationToken ct);
    ResolvedValue Resolve(Guid variableId, string modeId);   // transitive alias, rejects cycles (Req 17.4)
}
```

```typescript
// Client resolvers (pure, property-tested)
function resolveVariable(varId: string, modeId: string, graph: VariableGraph): ResolvedValue; // detects cycles
function eligibleVariables(property: PropertyKey, vars: DesignVariable[]): DesignVariable[];   // scope filter (Req 17.7)
function applyStyle(layer: Layer, style: DesignStyle): Layer;      // binds property
function detachStyle(layer: Layer, style: DesignStyle): Layer;     // copies current values (Req 16.4)
```

### Extended Component Model (Client + Server)

Extends the Studio's `IComponentLibraryService` with component properties, variants/component sets, instance-swap, and override preservation on swap (Requirement 18).

```typescript
type ComponentPropertyDef =
  | { name: string; type: 'boolean'; default: boolean; boundTo: { layerId: string; prop: 'visible' } }
  | { name: string; type: 'text'; default: string; boundTo: { layerId: string; prop: 'characters' } }
  | { name: string; type: 'instance-swap'; default: string; boundTo: { layerId: string } }
  | { name: string; type: 'variant'; values: string[] };

interface ComponentResolver {
  selectVariant(set: ComponentSet, props: Record<string,string>): string;      // Req 18.2
  applyProps(instance: Instance, def: ComponentDef): Layer[];                   // Req 18.4, 18.5, 18.6
  propagate(def: ComponentDef, instances: Instance[]): Instance[];             // skip overridden (Req 18.8)
  resetOverrides(instance: Instance, def: ComponentDef): Instance;              // idempotent (Req 18.8)
  swapMain(instance: Instance, from: ComponentDef, to: ComponentDef): Instance; // preserve compatible overrides (Req 18.9)
}
```

### Prototype Engine & Present Mode (Client)

Interactions/flows authoring and the runtime that executes them (Requirements 19, 20).

```typescript
interface Interaction { id: string; sourceLayerId: string; trigger: Trigger; actions: PrototypeAction[]; }
interface PrototypeFlow { id: string; name: string; startFrameId: string; }

interface PrototypeRuntime {
  start(flow: PrototypeFlow): PresentState;
  fire(state: PresentState, trigger: TriggerEvent): PresentState;  // executes actions/animations (Req 20.2)
  navigate(state: PresentState, dir: 'next'|'back'): PresentState; // Req 20.4
}
```

### Export / Slice Service (Client request + Server render)

Per-Layer export settings, slices, formats/scales, and vector export (Requirement 22). Raster/vector rendering runs server-side for deterministic, sandbox-free output and to reuse object storage.

```csharp
public interface IExportRenderService {
    Task<ExportAsset> RenderAsync(Guid designId, ExportRequest req, CancellationToken ct); // PNG/JPG/SVG/PDF/WebP
}
public record ExportRequest(Guid PageId, string? LayerId, ExportFormat Format, double Scale, string Suffix, bool SliceBounds);
// Filename = layerName + suffix (Req 22.2); SVG/PDF preserve vector (Req 22.7) via SvgSanitizer for safety (Req 27.6)
```

### Tool Controller & Contextual Toolbar (Client)

Owns the active Tool, cursor, creation gestures, and return-to-move behavior; routes commands through the Studio command registry (Requirement 23).

```typescript
type Tool = 'move'|'scale'|'frame'|'rectangle'|'ellipse'|'line'|'arrow'|'polygon'|'star'|'pen'|'pencil'|'text'|'hand'|'comment'|'slice';
interface ToolController {
  active: Tool; locked: boolean;
  activate(tool: Tool, opts?: { lock?: boolean }): void;      // Req 23.2
  onPrimaryActionComplete(): void;                            // returns to move unless locked (Req 23.3)
}
```

### Collaboration Extensions (Client)

Cursor chat, reactions, spotlight over the existing awareness channel (Requirement 24); ephemeral only.

---

## Data Models

All entities carry `OrganizationId` and are protected by RLS. Existing `InfraDesign`/`DesignNode`/`DesignEdge` are unchanged; `resource` Layers project onto `DesignNode` for generation.

```csharp
public class Page {
    public Guid Id; public Guid OrganizationId; public Guid DesignId;
    public string Name; public int Order; public string ViewportJson; // per-page viewport (Req 15.4)
}

public class DesignLayer {
    public Guid Id; public Guid OrganizationId; public Guid DesignId; public Guid PageId;
    public string Kind; public string Name;
    public Guid? ParentId; public int Order;           // acyclic; unique within design (Req 25.7)
    public bool Visible; public bool Locked; public bool IsMask;
    public double X, Y, Width, Height, Rotation; public bool FlipX, FlipY;
    public double Opacity; public string BlendMode;
    public string? CornerRadiiJson; public double? CornerSmoothing;
    public string FillsJson; public string StrokesJson; public string EffectsJson;
    public string? ConstraintsJson; public string? AutoLayoutJson; public string? LayoutGridsJson;
    public bool? ClipContent;
    public string? StyleBindingsJson; public string? VariableBindingsJson;
    public string DataJson;                            // kind-specific (vector/text/image/resource/connector)
    public string? ExportSettingsJson;
    public Guid? ResourceNodeId;                        // link to DesignNode when kind == resource
}

public class DesignStyle {
    public Guid Id; public Guid OrganizationId; public Guid DesignId;
    public string Kind;      // color | text | effect | grid
    public string Name;      // "/"-separated groups (Req 16.6)
    public string DefinitionJson; public Guid? LibraryVersionId;  // published (Req 16.7)
}

public class VariableCollection { public Guid Id; public Guid OrganizationId; public Guid DesignId; public string Name; public string ModesJson; }
public class DesignVariable {
    public Guid Id; public Guid OrganizationId; public Guid CollectionId;
    public string Name; public string Type;      // color | number | string | boolean
    public string ValuesJson;                     // modeId -> value|alias  (Req 17.2, 17.4)
    public string ScopesJson;                     // property categories (Req 17.7)
}

public class ComponentPropertyDef { public Guid Id; public Guid OrganizationId; public Guid ComponentId; public string Name; public string Type; public string ConfigJson; }
// ComponentVariant extends the Studio's variant with variant-property mappings.

public class Interaction {
    public Guid Id; public Guid OrganizationId; public Guid DesignId; public Guid SourceLayerId;
    public string TriggerJson; public string ActionsJson;  // navigate/overlay/scroll/set-var/etc. (Req 19)
}
public class PrototypeFlow { public Guid Id; public Guid OrganizationId; public Guid DesignId; public string Name; public Guid StartFrameId; public string? DeviceJson; }

public class Guide { public Guid Id; public Guid OrganizationId; public Guid PageId; public string Axis; public double Position; } // Req 21.1
public class ExportSettingRow { public Guid Id; public Guid OrganizationId; public Guid LayerId; public string Format; public double Scale; public string Suffix; }

public class Asset { public Guid Id; public Guid OrganizationId; public string Kind; /* image|font */ public string BlobKey; public string ContentType; public long Bytes; public string Sha256; }
```

### CRDT Document Shape (client-authoritative, server-relayed)

```jsonc
{
  "pages":   { "<pageId>": { "name": "Page 1", "order": 0, "layerRoot": ["<layerId>", ...] } },
  "layers":  { "<layerId>": { "kind": "rectangle", "name": "...", "parentId": null, "order": 0,
                              "transform": {"x":0,"y":0,"width":100,"height":40,"rotation":0,"flipX":false,"flipY":false},
                              "opacity": 1, "blendMode": "normal",
                              "fills": [...], "strokes": [...], "effects": [...],
                              "constraints": {...}, "autoLayout": {...}, "data": {...} } },
  "styles":    { "<styleId>": {...} },
  "variables": { "collections": {...}, "variables": {...} },
  "components":{ "<componentId>": { "properties": [...], "variants": [...] } },
  "prototype": { "flows": [...], "interactions": [...] }
  // cursor chat / reactions / spotlight travel on the awareness channel, never here (Req 24.6)
}
```

### Persistence & Migrations

New tables follow existing EF Core conventions (snake_case, `HasColumnName`) and add org-scoped RLS policies in a migration mirroring `EnableRowLevelSecurity`. Deleting a Design cascades to Pages, Layers, Styles, Variables (+collections), Component properties/variants, Interactions/Flows, Guides, and Export settings in a single transaction (Requirement 25.5). Images/fonts/exports live in object storage keyed by `OrganizationId` with content-hash de-duplication; the DB stores only metadata. `DesignLayer.ResourceNodeId` keeps the generation source of truth in `DesignNode`.

---

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — a formal, machine-verifiable statement about what the system should do.* Properties below are universally quantified and trace to the requirements they validate. Redundant criteria are consolidated. Properties whose primary subject is external I/O, timing, live rendering performance, or realtime transport are covered by integration/example/performance tests in the Testing Strategy instead. Collaboration convergence for Layers is inherited from `visual-infra-studio` Property 30 (the Layer document is stored in the same CRDT) and is not re-derived here.

### Layer Model

### Property 1: Group/ungroup round-trips the layer tree
*For any* layer tree and any selection of two or more layers, grouping then ungrouping the resulting group restores each layer's parent, sibling order, and relative position to the pre-group state.
**Validates: Requirements 1.10**

### Property 2: Reparent/reorder preserves an acyclic tree and permuted z-order
*For any* layer tree and any sequence of reparent/reorder operations, the parent relation remains acyclic, every layer has exactly one parent path to a page root, and each sibling ordering is a permutation of its previous ordering; any operation that would create a cycle is rejected leaving the tree unchanged.
**Validates: Requirements 1.2, 1.5, 25.7**

### Property 3: Visibility and lock cascade and round-trip
*For any* layer and its descendants, hiding the layer makes the layer and all descendants non-rendered while leaving them in the tree, showing it restores them, and toggling visibility (or lock) twice yields the original flags.
**Validates: Requirements 1.6, 1.7**

### Property 4: Layers-panel search returns exactly the case-insensitive name matches with ancestors
*For any* layer tree and query string, the search result is exactly the set of layers whose name contains the query case-insensitively, together with the ancestors required to reveal them, and no other layers.
**Validates: Requirements 1.9**

### Shapes and Vectors

### Property 5: Shape creation matches the normalized drag rectangle and modifiers
*For any* drag from point A to point B, the created shape's bounds equal the normalized rectangle of A and B; with the constrain modifier the bounds are square; with the from-center modifier the bounds are centered on A.
**Validates: Requirements 2.2, 2.3, 2.4**

### Property 6: Vector anchor add/delete round-trips and mirroring constrains handles
*For any* vector network, adding an anchor and then deleting it restores the original network; and setting a point's mirror mode to angle (or angle-and-length) makes its two handles satisfy the mirror invariant (opposite direction, and equal length for angle-and-length).
**Validates: Requirements 3.4, 3.5**

### Property 7: Boolean operations obey set semantics
*For any* two or more closed paths and any boolean op (union/subtract/intersect/exclude), a sampled point lies inside the result path if and only if it satisfies the op's set predicate over the operands' fill tests.
**Validates: Requirements 3.7**

### Text

### Property 8: Text resize modes and case transform are deterministic
*For any* text content and style, auto-width and auto-height produce a box whose measured size encloses the content, fixed mode with truncation never reports a content height exceeding the box, and case transformation is a pure function of the input string and case mode.
**Validates: Requirements 4.5, 4.6, 4.7**

### Property 9: Text runs partition the content
*For any* text of length n and any sequence of range-formatting operations, the resulting runs are non-overlapping, sorted, and exactly cover the interval [0, n).
**Validates: Requirements 4.4**

### Paints, Strokes, Effects, Appearance

### Property 10: Paint/effect lists composite in order and visibility-off equals absent
*For any* fill or effect list, compositing respects list order, reordering is an order-preserving permutation of the list, and rendering with an item's visibility off is identical to rendering the list with that item removed.
**Validates: Requirements 5.1, 5.6, 7.1, 7.5, 7.6**

### Property 11: Gradient stops are normalized and ordered
*For any* set of gradient stops, the normalized stops are sorted by position, every position lies in [0,1], and normalization is idempotent.
**Validates: Requirements 5.3**

### Property 12: Opacity clamps and blend mode is valid
*For any* opacity input, the stored opacity is clamped to [0,1] (0–100%); and any assigned blend mode is a member of the supported blend-mode set.
**Validates: Requirements 8.1, 8.2**

### Property 13: Flip is involutive and rotation composes about the center
*For any* layer, flipping the same axis twice yields the original geometry and preserves the bounding-box position, and applying rotations r1 then r2 equals a single rotation of (r1+r2) mod 360 about the layer's center.
**Validates: Requirements 8.5, 8.6, 8.7**

### Property 14: Stroke outer extent follows alignment and weight
*For any* stroke weight w and alignment, the outer geometric extent added beyond the layer path is w for outside, w/2 for center, and 0 for inside; per-side weights apply independently to their sides.
**Validates: Requirements 6.2, 6.3**

### Frames, Constraints, and Layout

### Property 15: Constraint resize matches the constraint formula
*For any* child within a frame resized from rect P to rect P', the child's new transform equals the closed-form result of its horizontal/vertical constraints (pin distances preserved for left/right/top/bottom, centered offset preserved for center, proportional for scale, stretched for left-right/top-bottom).
**Validates: Requirements 9.3, 9.4**

### Property 16: Layout-grid lines match count, gutter, and margin
*For any* frame rectangle and column/row/uniform grid definition, the computed grid line positions match the arithmetic implied by count, gutter, margin, and alignment, and lie within the frame bounds.
**Validates: Requirements 9.5**

### Property 17: Auto Layout positions children by spacing, padding, and alignment; hug sizing fits contents
*For any* Auto Layout frame and ordered children, each child's position along the primary axis equals the cumulative sum of preceding child sizes plus spacing plus leading padding, the counter-axis offset matches the counter alignment, and hug sizing sets the frame size to the content extent plus padding.
**Validates: Requirements 10.1, 10.2, 10.3, 10.8**

### Property 18: Auto Layout fill divides free space
*For any* Auto Layout frame with one or more fill-sized children, the free space (frame primary size minus fixed/hug children minus spacing and padding) is divided among the fill children equally up to a whole-unit remainder, and no child receives negative size.
**Validates: Requirements 10.4**

### Property 19: Auto Layout reflow keeps children contiguous and ordered
*For any* Auto Layout frame, after adding, removing, or reordering a child the laid-out children remain in document order with the configured spacing and no overlaps along the primary axis.
**Validates: Requirements 10.5**

### Transform and Arrangement

### Property 20: Numeric transform, pixel snapping, and keyboard steps are exact
*For any* numeric x/y/width/height/rotation input, the applied transform equals the input; with pixel snapping the stored position/size are integers; and a keyboard nudge/resize changes exactly one axis by 1 unit (10 with the large-step modifier).
**Validates: Requirements 11.5, 11.6, 11.7**

### Property 21: Scale tool scales style metrics; plain resize preserves them
*For any* layer and resize factor, the scale tool multiplies stroke weight, font size, corner radius, and effect offsets/radii by the factor, while a plain resize changes only geometry (width/height) and leaves those metrics unchanged.
**Validates: Requirements 11.3, 11.4**

### Property 22: Alignment equalizes the aligned coordinate; distribution equalizes gaps and preserves endpoints
*For any* selection, an alignment command makes the corresponding coordinate equal across the selection, and a distribute command over three or more layers yields equal gaps (or equal centers) with the two extreme layers unmoved.
**Validates: Requirements 12.1, 12.2**

### Property 23: Tidy-up and smart-selection spacing produce equal gaps
*For any* multi-selection and a target spacing value, tidy-up/smart-spacing arranges the layers so consecutive gaps along each used axis equal the target within tolerance.
**Validates: Requirements 12.3, 12.5, 12.6**

### Duplicate and Paste

### Property 24: Duplicate-and-repeat reproduces the last positional delta
*For any* layer, duplicating it, moving the duplicate by delta d, then duplicating again places the new duplicate offset by exactly d from the previous duplicate.
**Validates: Requirements 13.2**

### Property 25: Paste-properties changes appearance only, not geometry
*For any* source and target layers, pasting properties copies the source's fills, strokes, effects, and text properties to the target while leaving the target's x, y, width, height, and rotation unchanged.
**Validates: Requirements 13.5**

### Masking and Images

### Property 26: Masks clip to opaque geometry and are reversible
*For any* mask layer and masked layers grouped together, a point renders in a masked layer if and only if it lies within the mask's opaque geometry, and removing the mask restores unmasked rendering for all previously masked layers.
**Validates: Requirements 14.1, 14.2, 14.3**

### Property 27: Image replace preserves bounds and scale mode; crop stays within bounds
*For any* image layer, replacing its image preserves the layer's bounds and fill scale mode, and any crop region remains within the layer bounds.
**Validates: Requirements 14.5, 14.6**

### Pages

### Property 28: Pages isolate layers/guides while sharing styles/variables/components
*For any* design with multiple pages, editing one page's layers or guides leaves every other page's layers and guides unchanged, while styles, variables, and components remain equal and shared across all pages.
**Validates: Requirements 15.1, 15.6**

### Property 29: Move/copy to page relocates or duplicates preserving configuration
*For any* selection and target page, move-to-page removes the layers from the source page and adds equivalent layers to the target, while copy-to-page leaves the source intact and adds equivalent copies to the target; layer configuration is preserved in both.
**Validates: Requirements 15.5**

### Styles and Variables

### Property 30: Apply/detach round-trips and edits propagate to bound, non-overridden layers
*For any* style and layer, applying the style then detaching it yields local values equal to the style's current values; editing a style updates exactly the layers bound to it that have not locally overridden the property, and never changes unbound or overridden layers.
**Validates: Requirements 16.2, 16.3, 16.4, 16.5**

### Property 31: Variable resolution uses the active mode, resolves aliases transitively, and rejects cycles
*For any* variable graph and active mode, resolving a variable returns that mode's value; an alias resolves to the transitively referenced concrete value; and any alias chain forming a cycle is rejected rather than resolved.
**Validates: Requirements 17.3, 17.4, 17.5, 17.6**

### Property 32: Variable binding eligibility respects type and scope
*For any* property and variable set, the variables offered for binding are exactly those whose type and declared scope are compatible with the property.
**Validates: Requirements 17.7**

### Components

### Property 33: Variant selection maps variant properties to a variant deterministically
*For any* component set and assignment of variant-property values, variant selection returns the single variant whose property mapping matches, deterministically, for every valid assignment.
**Validates: Requirements 18.2**

### Property 34: Boolean and text component properties drive nested layers on instances
*For any* instance and component with a boolean property bound to a nested layer's visibility (or a text property bound to a nested text layer), the instance renders that nested layer's visibility (or text) equal to the instance's property value.
**Validates: Requirements 18.4, 18.5**

### Property 35: Definition changes skip overridden properties and reset is an idempotent fresh instance
*For any* component and its instances, propagating a definition change updates each instance's non-overridden properties to the new values while overridden properties keep their local value, and resetting overrides yields configuration equal to a freshly placed instance of the same definition; a second reset changes nothing.
**Validates: Requirements 18.7, 18.8**

### Property 36: Component swap preserves exactly the compatible overrides
*For any* instance swapped from component A to component B, an override is retained if and only if its target layer and property exist in B; all other overrides are dropped.
**Validates: Requirements 18.9**

### Prototyping

### Property 37: Prototype connections create navigate interactions; deleting a target invalidates references
*For any* drag from a layer to a target frame, a navigate-to interaction to that frame is created on the layer; and deleting a frame removes or invalidates every interaction whose action targets it, leaving no interaction pointing at a missing frame.
**Validates: Requirements 19.5, 19.9**

### Property 38: Flow navigation traverses next and back consistently
*For any* flow and sequence of navigate/back operations from the starting point, next advances along the taken interactions and back returns to the immediately preceding frame in the navigation history, never underflowing past the starting point.
**Validates: Requirements 20.4**

### Guides, Measurement, and Export

### Property 39: Guide create/remove round-trips and snapping picks the nearest within threshold
*For any* page and guide, creating a guide at position p then removing it restores the original guide set; and with guide snapping enabled, a moved layer edge within the snap threshold snaps to the nearest guide, and never snaps when outside the threshold.
**Validates: Requirements 21.1, 21.2, 21.3**

### Property 40: Measurement equals the signed edge gap
*For any* pair of layers (or a layer and its parent frame), the reported measurement equals the signed distance between the relevant edges along each axis.
**Validates: Requirements 21.4, 21.5**

### Property 41: Export naming and sizing follow the settings and slice bounds
*For any* layer with export settings, each produced asset is named with the layer name plus the setting's suffix, its raster dimensions equal the layer size times the setting's scale (rounded to whole pixels), and a slice export's bounds equal the slice region independent of object bounds.
**Validates: Requirements 22.1, 22.2, 22.4, 22.8**

### Tools

### Property 42: Tool activation and command equivalence
*For any* tool, activating it sets the active tool and cursor; a non-move tool returns to move after completing its primary action unless locked; and invoking a tool/command via shortcut, toolbar, or command palette produces the same resulting tool/command state.
**Validates: Requirements 23.2, 23.3, 23.7**

### Collaboration, Persistence, Interop, and Security

### Property 43: Cursor chat and reactions are ephemeral
*For any* sequence of cursor-chat and reaction events, the persisted design document and every version snapshot contain none of those events.
**Validates: Requirements 24.6**

### Property 44: Save-then-load round-trips the full design including legacy layers
*For any* design (including one containing legacy resource layers and edges), serializing and then deserializing it yields pages, layers (all kinds and properties), styles, variables, components, interactions, guides, and export settings equivalent to the original.
**Validates: Requirements 25.2, 25.3, 25.4**

### Property 45: Design deletion leaves no orphans
*For any* design with associated pages, layers, styles, variables, components, interactions, guides, and export settings, deleting the design removes all associated records so that none referencing the deleted design remains.
**Validates: Requirements 25.5**

### Property 46: Generation ignores visual layers and is invariant to design-only properties
*For any* design, generated Terraform depends only on the `resource` layers and their infrastructure connectivity: adding, removing, or restyling visual layers, and setting design-only properties (fills, effects, opacity, rotation, styles, variables, non-container visual nesting) on `resource` layers, produces byte-identical generated output; infrastructure container relationships still produce their Terraform parent relationships.
**Validates: Requirements 26.1, 26.2, 26.3, 26.5**

### Property 47: Layer accessible names convey name and kind
*For any* layer, its assigned accessible name contains both the layer's name and a human-readable form of its layer kind.
**Validates: Requirements 27.5**

### Property 48: SVG output is injection-safe
*For any* user-provided text, image metadata, or imported content rendered or exported as SVG, the produced SVG contains no active script elements, event-handler attributes, or external references that would execute when the SVG is opened.
**Validates: Requirements 27.6**

### Property 49: Quota enforcement rejects exactly the actions that exceed a limit
*For any* current count, plan quota, and requested action over pages/layers/styles/variables/components, the action is rejected if and only if it would push the count above the limit, and rejection identifies which limit was reached.
**Validates: Requirements 27.8**

---

## Error Handling

The feature follows the platform's error conventions: controllers translate domain/validation exceptions into structured `{ error, detail? }` responses with appropriate status codes; the client surfaces user-facing messages without stack traces; backend failures are logged with correlation.

| Category | Examples | Handling |
|----------|----------|----------|
| Invalid tree operation | Reparent creating a cycle, deleting the only Page | Reject and leave the tree/design unchanged (Req 25.7, 15.3, Property 2). |
| Layout/constraint edge cases | Fill with no free space, hug with no children, zero-size frame | Clamp to non-negative sizes; degrade to fixed; never produce negative geometry (Property 18). |
| Variable resolution failure | Alias cycle, missing mode value | Reject cyclic aliases; fall back to the collection's default mode when a mode value is absent, and flag it (Req 17.4). |
| Style/variable binding mismatch | Binding an incompatible variable to a property | Offer only eligible variables; reject incompatible binding requests (Req 17.7, Property 32). |
| Font/image issues | Missing font, oversized or invalid image | Substitute fallback font and flag (Req 4.8); validate type/size and reject invalid or oversized media (Req 27.7). |
| Prototype dangling references | Deleted target frame | Invalidate referencing interactions and inform the user (Req 19.9, Property 37). |
| Export failures | Unsupported effect in SVG/PDF, render error | Rasterize the unsupported region with a reported fallback (Req 22.7); return a structured export error otherwise. |
| SVG/asset safety | Script or external refs in imported SVG | Sanitize on import and export; strip active content (Req 27.6, Property 48). |
| Quota exceeded | Too many pages/layers/styles/variables/components | Reject naming the limit and how to raise it (Req 27.8, Property 49). |
| Authorization | Cross-org access, insufficient role, expired share link | Reuse the Studio's decisions: cross-org 404, role 403, share-link denial. |
| Realtime disruption | WebSocket drop | Reuse the Studio's offline queue + lossless reconnect; ephemeral cursor-chat/reactions simply stop. |
| Generation invariance breach (defensive) | A visual layer erroneously reaching generation | Generation reads only the resource projection; a guard asserts no non-resource layer influences output (Property 46). |

### Concurrency and Consistency

- The Layer document lives in the Studio's CRDT, so concurrent design edits converge deterministically (inherits Studio Property 30); nested property maps keep concurrent edits to different properties lossless.
- Layout is a pure function of the document; every client recomputes the same geometry from converged state, so no layout result is transmitted or arbitrated.
- Persistence is decoupled and debounced exactly as in the Studio (≤1 persistence/5s), and deletion is atomic (Property 45).

---

## Testing Strategy

The feature uses a **dual approach**: property-based tests for universal correctness and example/integration/performance tests for specific behaviors, external services, and rendering.

### Property-Based Testing

Property-based tests validate the 49 correctness properties above. PBT fits because the core — tree operations, vector geometry and booleans, text run partitioning, paint/effect ordering, transforms, constraint/Auto-Layout math, style/variable resolution, component override resolution, export naming, generation-invariance, and access/quota predicates — is pure functions and deterministic state transitions over large input spaces.

**Libraries (do not implement PBT from scratch):**
- **Frontend / TypeScript** (tree ops, vector/boolean geometry, text runs, paints/effects, transforms, layout, style/variable/component resolvers, export naming, tool state): `fast-check` with Vitest.
- **Backend / .NET** (persistence round-trip, deletion, generation-invariance, quota, variable resolution, SVG sanitization): `FsCheck` with xUnit, matching the existing stack.

**Requirements for every property test:**
- Minimum **100 iterations** per property.
- Tag each test with a comment: `Feature: figma-grade-canvas, Property {number}: {property_text}`.
- Implement each correctness property as a **single** property-based test with custom generators.
- Each property test maps to exactly one design property.

**Key generators:**
- `genLayerTree` — random nestable trees of mixed kinds with valid parent/order; used by tree ops, persistence, deletion, generation-invariance.
- `genVectorNetwork` / `genClosedPaths` — anchors/handles and closed polygons for vector edit and boolean set-semantics.
- `genTextData` — content plus range-format operation streams for run partitioning and resize modes.
- `genAutoLayout` / `genConstraintCase` — frames, children, sizing modes, and resize deltas for layout math.
- `genVariableGraph` — collections/modes/aliases including cyclic candidates for resolution and cycle rejection.
- `genComponentDef` — definitions with properties/variants/overrides for propagation, reset, and swap.
- `genExportSetting` — names/suffixes/scales/formats and slice regions for naming/sizing.
- `genResourcePlusVisualDesign` — designs mixing resource and visual layers for generation-invariance (Property 46).
- `genAdversarialSvgContent` — text/metadata seeded with `<script>`, `on*=` handlers, and external refs for sanitization (Property 48).

**Example property test shape (TypeScript / fast-check):**

```typescript
import fc from 'fast-check';
// Feature: figma-grade-canvas, Property 13: Flip is involutive and rotation composes about the center
test('flip is involutive; rotation composes about center', () => {
  fc.assert(fc.property(genTransform(), fc.constantFrom('x','y'),
    (t, axis) => {
      const once = flip(t, axis);
      const twice = flip(once, axis);
      expect(twice).toEqual(t);                       // involution
      expect(boundingBoxPosition(twice)).toEqual(boundingBoxPosition(t));
    }), { numRuns: 100 });
});
```

### Unit / Example Tests

For behavior not universally quantified:
- Shape from-center/constrain gestures at exact modifier boundaries; polygon/star point-count and inner-radius editing (Req 2.6, 2.7).
- Pen close-path and pencil approximation, outline-stroke and flatten shape cases (Req 3.3, 3.6, 3.8, 3.9).
- Text truncation with ellipsis and vertical alignment (Req 4.3, 4.7).
- Gradient on-canvas handle editing (Req 5.4); eyedropper sampling (Req 5.8).
- Present-mode animation dispatch and easing selection, overlay position options, fixed/sticky scroll (Req 19.7, 19.8, 20.2, 20.3).
- Contextual toolbar content per selection kind; shortcut reference contents (Req 23.4, 23.6).
- Empty/loading states and error-message formatting without stack traces (Req 27, Studio 25.5/25.6).

### Integration Tests (1–3 representative cases each)

For external services and infrastructure:
- Asset upload/validation/limits and object-storage round-trip; rejection of oversized/invalid media (Req 27.7).
- Server-side export rendering for PNG/JPG/WebP/SVG/PDF, including vector fidelity and the reported rasterize-fallback path (Req 22.5, 22.7).
- SVG sanitization end-to-end on import and export (Req 27.6) — complements Property 48's logic-level test.
- Style/variable publish to a Library and cross-design consumption via the Studio's Library mechanism (Req 16.7).
- RLS enforcement for pages/layers/styles/variables/components across orgs (Req 25.1).
- Legacy-design load and legacy-designer save-without-destruction of additive design data (Req 25.3, 25.4).
- Prototype share-link Present-Mode access honoring role/expiry (Req 20.6) — reuses Studio share-link tests.

### Performance Tests

Against the reference hardware profile (Requirement 27.1–27.3):
- ≥30 FPS during pan/zoom at 5000 mixed layers (vectors, text, images); single-property edit re-renders only the affected layer and dependents; virtualization renders only near-viewport layers; Auto Layout re-flow of a large frame stays within an interactive budget. Measured with rendering benchmarks, not PBT.

### Accessibility Tests

- Automated axe checks and the existing `radixA11y` pattern for tool buttons, panels, focus order, focus indicators, and field/error association (Req 27.4, 27.5).
- Property tests cover accessible-name derivation (Property 47).
- Full WCAG conformance requires manual testing with assistive technologies and expert review, which automated tests cannot fully replace.

### End-to-End Tests

Extend the existing Playwright suite (`e2e/specs`) with design flows: draw shapes and vectors, add and format text, apply fills/strokes/effects, build an Auto Layout frame with constraints, create styles and variables and switch modes, make a component with properties/variants and swap an instance, wire a prototype and run Present Mode, manage pages, export assets, and confirm Terraform generation is unchanged when visual layers are added — validating the integrated experience across client, API, and realtime channel.
