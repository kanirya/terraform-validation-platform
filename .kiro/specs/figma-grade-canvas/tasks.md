# Implementation Plan: Figma-Grade Canvas

## Overview

This plan implements Figma-Grade Canvas as a superset design editor layered on the existing Visual Infra Studio, following the platform's Clean Architecture on the backend (.NET: Domain, Application, Infrastructure, Api) and React + TypeScript on the frontend. Work proceeds bottom-up: backend domain/persistence and the design-document service first, then the pure client core (layer tree, vector/text/paint/layout/transform math, style/variable/component resolvers), then the interactive tools, panels, prototype/present mode, export, and finally API wiring and end-to-end integration. Throughout, Terraform generation stays invariant to design-only data.

This feature **reuses** the Studio's canvas viewport, Yjs CRDT transport, presence/follow/locks, per-user undo, command palette, theming, comments/review, versioning/branching, permissions/sharing/quotas/audit, and the HCL generator/importer. Those are integration points, not re-implementation targets.

Backend property tests use FsCheck + xUnit; frontend property tests use fast-check + Vitest. Each property test runs a minimum of 100 iterations and is tagged with a comment of the form `Feature: figma-grade-canvas, Property {number}: {property_text}`. Each property test maps to exactly one correctness property from the design.

## Tasks

- [ ] 1. Backend design-document domain, persistence, and RLS
  - [x] 1.1 Define design-document domain entities
    - Add `Page`, `DesignLayer` (with kind-specific `DataJson`), `DesignStyle`, `VariableCollection`, `DesignVariable`, `ComponentPropertyDef`, `ComponentVariant` (extend existing), `Interaction`, `PrototypeFlow`, `Guide`, `ExportSettingRow`, and `Asset`, plus the `LayerKind`/`StyleKind`/`VariableType`/`Trigger`/`ActionType` enums
    - Every entity carries `OrganizationId`; `DesignLayer` links to `DesignNode` via `ResourceNodeId` for the resource kind; keep existing `InfraDesign`/`DesignNode`/`DesignEdge` unchanged
    - Enforce invariants: unique layer/page ids per Design, acyclic `ParentId`, and per-collection mode consistency
    - _Requirements: 25.1, 25.2, 25.7_

  - [ ] 1.2 Add EF Core configuration, migration, and RLS policies
    - Map new entities with snake_case columns per existing conventions; JSON columns for paints/effects/constraints/auto-layout/data/values
    - Create a migration mirroring `EnableRowLevelSecurity` adding org-scoped RLS policies for every new table
    - Configure cascade delete so removing a Design removes its pages, layers, styles, variables/collections, component properties/variants, interactions/flows, guides, and export settings in one transaction
    - _Requirements: 25.1, 25.5_

  - [x]* 1.3 Write property test for orphan-free deletion
    - **Property 45: Design deletion leaves no orphans**
    - **Validates: Requirements 25.5**

- [ ] 2. Backend design-document service, serialization, and quotas
  - [ ] 2.1 Implement `IDesignDocumentService` save/load and legacy compatibility
    - Serialize/deserialize the full document (pages, layers, styles, variables, components, interactions, guides, export settings); load legacy `DesignNode`/`DesignEdge`/`canvasJson` as `resource` layers and connectivity; merge-preserve additive design data on legacy-designer save
    - _Requirements: 25.2, 25.3, 25.4, 25.6_

  - [ ] 2.2 Implement quota enforcement for design artifacts
    - Enforce Plan Quotas for pages per Design, layers per Page, styles, variables, and components per Organization via the Studio's `IQuotaService`; reject naming the exceeded limit
    - _Requirements: 27.8_

  - [x]* 2.3 Write property test for save-then-load round-trip
    - **Property 44: Save-then-load round-trips the full design including legacy layers**
    - **Validates: Requirements 25.2, 25.3, 25.4**

  - [x]* 2.4 Write property test for quota enforcement
    - **Property 49: Quota enforcement rejects exactly the actions that exceed a limit**
    - **Validates: Requirements 27.8**

- [ ] 3. Client layer document and pure tree operations
  - [ ] 3.1 Implement the Layer document over the Studio CRDT
    - Model the unified `Layer` tree in the Studio's Yjs document (`pages`, `layers` nested maps); implement `group`/`ungroup`/`reparent`/`reorder`/`setVisible`/`setLocked`/`searchByName`; project `resource` layers onto existing node handling
    - Reject reparent operations that would create a cycle; keep ids unique
    - _Requirements: 1.1, 1.2, 1.4, 1.5, 1.6, 1.7, 1.8, 1.9, 1.10, 1.11, 25.7_

  - [ ] 3.2 Implement the Layers panel
    - Tree view with name, kind icon, visibility/lock toggles, drag-reorder/reparent, rename, search filter, and two-way selection sync with the canvas
    - _Requirements: 1.3, 1.4, 1.6, 1.7, 1.8, 1.9_

  - [x]* 3.3 Write property test for group/ungroup round-trip
    - **Property 1: Group/ungroup round-trips the layer tree**
    - **Validates: Requirements 1.10**

  - [x]* 3.4 Write property test for acyclic reparent and permuted z-order
    - **Property 2: Reparent/reorder preserves an acyclic tree and permuted z-order**
    - **Validates: Requirements 1.2, 1.5, 25.7**

  - [x]* 3.5 Write property test for visibility/lock cascade and round-trip
    - **Property 3: Visibility and lock cascade and round-trip**
    - **Validates: Requirements 1.6, 1.7**

  - [x]* 3.6 Write property test for layers-panel search
    - **Property 4: Layers-panel search returns exactly the case-insensitive name matches with ancestors**
    - **Validates: Requirements 1.9**

- [ ] 4. Scene renderer and virtualization
  - [ ] 4.1 Implement the Scene Renderer alongside React Flow
    - Retained-mode 2D rendering of design layers back-to-front by unified z-order; compositor orders design layers with resource-node rendering; viewport culling and per-layer memoization; invalidate only edited layer + render-dependents (mask children, Auto Layout siblings, style/variable consumers)
    - _Requirements: 27.1, 27.2, 27.3_

- [ ] 5. Shape drawing tools
  - [ ] 5.1 Implement rectangle, ellipse, line, arrow, polygon, and star tools
    - Drag-to-create with normalized bounds; constrain-proportions and from-center modifiers; click-to-create default size; polygon/star point count and star inner-radius; per-corner radii on rectangles; default fill/no stroke
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6, 2.7, 2.8_

  - [x]* 5.2 Write property test for shape creation and modifiers
    - **Property 5: Shape creation matches the normalized drag rectangle and modifiers**
    - **Validates: Requirements 2.2, 2.3, 2.4**

- [ ] 6. Vector engine — pen, pencil, path editing, and booleans
  - [ ] 6.1 Implement the vector engine and pen/pencil tools
    - Vector network model (anchors, segments, closed flag); pen add-anchor (straight/curved), close path; vector edit mode (select/move/add/delete anchors, adjust handles); handle mirroring modes; pencil freehand approximation; boolean union/subtract/intersect/exclude with editability; flatten; outline-stroke; point-in-path fill test
    - _Requirements: 3.1, 3.2, 3.3, 3.4, 3.5, 3.6, 3.7, 3.8, 3.9_

  - [x]* 6.2 Write property test for anchor add/delete and handle mirroring
    - **Property 6: Vector anchor add/delete round-trips and mirroring constrains handles**
    - **Validates: Requirements 3.4, 3.5**

  - [x]* 6.3 Write property test for boolean set semantics
    - **Property 7: Boolean operations obey set semantics**
    - **Validates: Requirements 3.7**

- [ ] 7. Text engine and rich typography
  - [ ] 7.1 Implement the text engine and text tool
    - Auto-width click and fixed-box drag creation; font family/style/weight/size, line-height, letter/paragraph spacing; per-range runs; alignment (h/v); decoration, case transform, lists; resize modes (auto-width/height/fixed) with measurement; truncation with ellipsis; font fallback with preserved selection and missing-font indication
    - _Requirements: 4.1, 4.2, 4.3, 4.4, 4.5, 4.6, 4.7, 4.8_

  - [x]* 7.2 Write property test for resize modes and case transform
    - **Property 8: Text resize modes and case transform are deterministic**
    - **Validates: Requirements 4.5, 4.6, 4.7**

  - [x]* 7.3 Write property test for run partitioning
    - **Property 9: Text runs partition the content**
    - **Validates: Requirements 4.4**

- [ ] 8. Paints, strokes, effects, and appearance
  - [ ] 8.1 Implement the paint/stroke/effect model and appearance controls
    - Ordered fill/stroke lists with per-item visibility/opacity/blend; solid/linear/radial/angular/diamond gradients with normalized stops and on-canvas handles; image fills (fill/fit/crop/tile); stroke weight/per-side/alignment/dash/caps/joins/endpoint decorations; drop/inner shadow, layer/background blur with ordering and visibility; opacity clamp; blend modes; per-corner radius and smoothing; rotation; flip; color picker with hex/RGB/HSL, eyedropper, recent/document colors
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.5, 5.6, 5.7, 5.8, 6.1, 6.2, 6.3, 6.4, 6.5, 6.6, 6.7, 7.1, 7.2, 7.3, 7.4, 7.5, 7.6, 8.1, 8.2, 8.3, 8.4, 8.5, 8.6, 8.7_

  - [x]* 8.2 Write property test for paint/effect ordering and visibility
    - **Property 10: Paint/effect lists composite in order and visibility-off equals absent**
    - **Validates: Requirements 5.1, 5.6, 7.1, 7.5, 7.6**

  - [x]* 8.3 Write property test for gradient stop normalization
    - **Property 11: Gradient stops are normalized and ordered**
    - **Validates: Requirements 5.3**

  - [x]* 8.4 Write property test for opacity clamp and blend-mode validity
    - **Property 12: Opacity clamps and blend mode is valid**
    - **Validates: Requirements 8.1, 8.2**

  - [x]* 8.5 Write property test for flip involution and rotation composition
    - **Property 13: Flip is involutive and rotation composes about the center**
    - **Validates: Requirements 8.5, 8.6, 8.7**

  - [x]* 8.6 Write property test for stroke outer extent
    - **Property 14: Stroke outer extent follows alignment and weight**
    - **Validates: Requirements 6.2, 6.3**

- [ ] 9. Layout engine — constraints, layout grids, and Auto Layout
  - [ ] 9.1 Implement frames, constraints, and layout grids
    - Frame creation with own coordinate space and clip-content; per-child horizontal/vertical constraints; constraint-based reposition/resize on frame resize; uniform/column/row layout grids with count/gutter/margin/alignment and overlay rendering; snap-to-grid; preset and custom frame sizes
    - _Requirements: 9.1, 9.2, 9.3, 9.4, 9.5, 9.6, 9.7, 9.8_

  - [ ] 9.2 Implement Auto Layout
    - Horizontal/vertical stacks; item spacing and per-side padding; primary/counter alignment; per-child fixed/hug/fill sizing with fill division; add/remove/reorder reflow; wrapping with row spacing; absolute-position exception; hug-contents frame sizing
    - _Requirements: 10.1, 10.2, 10.3, 10.4, 10.5, 10.6, 10.7, 10.8_

  - [x]* 9.3 Write property test for constraint resize
    - **Property 15: Constraint resize matches the constraint formula**
    - **Validates: Requirements 9.3, 9.4**

  - [x]* 9.4 Write property test for layout-grid lines
    - **Property 16: Layout-grid lines match count, gutter, and margin**
    - **Validates: Requirements 9.5**

  - [x]* 9.5 Write property test for Auto Layout positioning and hug sizing
    - **Property 17: Auto Layout positions children by spacing, padding, and alignment; hug sizing fits contents**
    - **Validates: Requirements 10.1, 10.2, 10.3, 10.8**

  - [x]* 9.6 Write property test for Auto Layout fill division
    - **Property 18: Auto Layout fill divides free space**
    - **Validates: Requirements 10.4**

  - [x]* 9.7 Write property test for Auto Layout reflow
    - **Property 19: Auto Layout reflow keeps children contiguous and ordered**
    - **Validates: Requirements 10.5**

- [ ] 10. Transform, precise positioning, and arrangement
  - [ ] 10.1 Implement transform handles, scale tool, and numeric transform
    - Resize/rotate handles; constrain-proportions resize; scale tool scaling stroke/font/radius/effects proportionally; plain resize geometry-only; numeric x/y/w/h/rotation inputs; pixel snapping; keyboard move/resize 1 and 10 units
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5, 11.6, 11.7_

  - [ ] 10.2 Implement alignment, distribution, smart selection, and tidy-up
    - Align/distribute over mixed selections (and single layer within a frame); smart-selection spacing/reorder handles; tidy-up to row/column/grid with inferred spacing; explicit spacing value
    - _Requirements: 12.1, 12.2, 12.3, 12.4, 12.5, 12.6_

  - [x]* 10.3 Write property test for numeric transform, pixel snapping, and keyboard steps
    - **Property 20: Numeric transform, pixel snapping, and keyboard steps are exact**
    - **Validates: Requirements 11.5, 11.6, 11.7**

  - [x]* 10.4 Write property test for scale-tool vs plain-resize metrics
    - **Property 21: Scale tool scales style metrics; plain resize preserves them**
    - **Validates: Requirements 11.3, 11.4**

  - [x]* 10.5 Write property test for alignment and distribution
    - **Property 22: Alignment equalizes the aligned coordinate; distribution equalizes gaps and preserves endpoints**
    - **Validates: Requirements 12.1, 12.2**

  - [x]* 10.6 Write property test for tidy-up and smart spacing
    - **Property 23: Tidy-up and smart-selection spacing produce equal gaps**
    - **Validates: Requirements 12.3, 12.5, 12.6**

- [ ] 11. Duplicate, copy/paste, and paste properties
  - [ ] 11.1 Implement duplicate/copy/paste behaviors
    - Duplicate with offset and selection swap; duplicate-and-repeat delta; copy/paste to page or into a selected layer's space; paste-here at pointer; paste-properties (fills/strokes/effects/text, not geometry); copy as PNG/SVG; paste image/SVG from clipboard
    - _Requirements: 13.1, 13.2, 13.3, 13.4, 13.5, 13.6, 13.7_

  - [x]* 11.2 Write property test for duplicate-and-repeat
    - **Property 24: Duplicate-and-repeat reproduces the last positional delta**
    - **Validates: Requirements 13.2**

  - [x]* 11.3 Write property test for paste-properties
    - **Property 25: Paste-properties changes appearance only, not geometry**
    - **Validates: Requirements 13.5**

- [ ] 12. Masking, image handling, and asset storage
  - [ ] 12.1 Implement backend asset storage and upload validation
    - `IAssetStorageService` writing images/fonts to org-scoped object storage with content-hash de-dup; validate type/size; reject invalid/oversized media; store metadata rows
    - _Requirements: 14.7, 27.7_

  - [ ] 12.2 Implement masking and image layers
    - Use-as-mask clipping within a group; render masked layers only within mask opaque geometry; remove-mask restore; image placement at natural aspect; crop mode (region/position/scale within bounds); image replace preserving bounds/scale mode; accept PNG/JPG/GIF/WebP/SVG
    - _Requirements: 14.1, 14.2, 14.3, 14.4, 14.5, 14.6, 14.7_

  - [x]* 12.3 Write property test for mask clipping and reversibility
    - **Property 26: Masks clip to opaque geometry and are reversible**
    - **Validates: Requirements 14.1, 14.2, 14.3**

  - [x]* 12.4 Write property test for image replace and crop bounds
    - **Property 27: Image replace preserves bounds and scale mode; crop stays within bounds**
    - **Validates: Requirements 14.5, 14.6**

- [ ] 13. Pages
  - [ ] 13.1 Implement pages
    - Multiple pages per Design with per-page layers/guides/viewport; create/rename/reorder/delete (reject deleting the only page); page switch restoring viewport; move/copy layers across pages; shared styles/variables/components; multi-page generation scope
    - _Requirements: 15.1, 15.2, 15.3, 15.4, 15.5, 15.6, 15.7_

  - [x]* 13.2 Write property test for page isolation and shared document scope
    - **Property 28: Pages isolate layers/guides while sharing styles/variables/components**
    - **Validates: Requirements 15.1, 15.6**

  - [x]* 13.3 Write property test for move/copy to page
    - **Property 29: Move/copy to page relocates or duplicates preserving configuration**
    - **Validates: Requirements 15.5**

- [ ] 14. Reusable styles
  - [ ] 14.1 Implement `IStyleService`, style resolver, and style UI
    - Create color/text/effect/grid styles from a layer; apply binding; edit propagation to bound non-overridden layers; detach copying current values; overridden-property detection; "/"-group organization; publish to Library via the Studio mechanism
    - _Requirements: 16.1, 16.2, 16.3, 16.4, 16.5, 16.6, 16.7_

  - [x]* 14.2 Write property test for apply/detach and edit propagation
    - **Property 30: Apply/detach round-trips and edits propagate to bound, non-overridden layers**
    - **Validates: Requirements 16.2, 16.3, 16.4, 16.5**

- [ ] 15. Design variables and modes
  - [ ] 15.1 Implement `IVariableService`, resolver, and variables UI
    - Variable collections with color/number/string/boolean variables; per-mode values; property binding and per-mode resolution; transitive alias with cycle rejection; per-scope Frame/Page mode; edit propagation; scope-based binding eligibility; presentation-only for resource layers (never emitted to Terraform)
    - _Requirements: 17.1, 17.2, 17.3, 17.4, 17.5, 17.6, 17.7, 17.8_

  - [x]* 15.2 Write property test for variable resolution, aliasing, and cycles
    - **Property 31: Variable resolution uses the active mode, resolves aliases transitively, and rejects cycles**
    - **Validates: Requirements 17.3, 17.4, 17.5, 17.6**

  - [x]* 15.3 Write property test for binding eligibility
    - **Property 32: Variable binding eligibility respects type and scope**
    - **Validates: Requirements 17.7**

- [ ] 16. Design components, variants, and component properties
  - [ ] 16.1 Extend the component model with properties, variants, and swap
    - Create component from selection (replace with instance); combine variants into a component set with variant properties; declare boolean/text/instance-swap/variant properties; bind boolean→visibility and text→characters on instances; instance-swap preserving compatible overrides; nested overrides without touching the definition; propagate skipping overrides; reset-overrides; swap-main preserving compatible overrides
    - _Requirements: 18.1, 18.2, 18.3, 18.4, 18.5, 18.6, 18.7, 18.8, 18.9_

  - [x]* 16.2 Write property test for variant selection
    - **Property 33: Variant selection maps variant properties to a variant deterministically**
    - **Validates: Requirements 18.2**

  - [x]* 16.3 Write property test for boolean/text component properties
    - **Property 34: Boolean and text component properties drive nested layers on instances**
    - **Validates: Requirements 18.4, 18.5**

  - [x]* 16.4 Write property test for propagation-skip and reset idempotence
    - **Property 35: Definition changes skip overridden properties and reset is an idempotent fresh instance**
    - **Validates: Requirements 18.7, 18.8**

  - [x]* 16.5 Write property test for override preservation on swap
    - **Property 36: Component swap preserves exactly the compatible overrides**
    - **Validates: Requirements 18.9**

- [ ] 17. Prototyping — interactions and flows
  - [ ] 17.1 Implement `IPrototypeService` and interaction authoring
    - Interactions (trigger + actions) on layers; supported triggers and actions (navigate/back/overlay open-swap-close/scroll-to/open-link/set-variable/conditional); animations with easing/duration; drag-to-connect creating navigate-to; flows with starting points; overlay options; fixed/sticky layers; delete-target invalidation
    - _Requirements: 19.1, 19.2, 19.3, 19.4, 19.5, 19.6, 19.7, 19.8, 19.9_

  - [x]* 17.2 Write property test for connection creation and dangling invalidation
    - **Property 37: Prototype connections create navigate interactions; deleting a target invalidates references**
    - **Validates: Requirements 19.5, 19.9**

- [ ] 18. Present mode and prototype sharing
  - [ ] 18.1 Implement the prototype runtime and Present Mode
    - Start a flow at its starting point; execute triggers/actions with animations/easing; device frames; scaling (fit/fill/actual) and next/back navigation; hotspot hints; share-link Present-Mode access via Studio share links; commenting in Present Mode
    - _Requirements: 20.1, 20.2, 20.3, 20.4, 20.5, 20.6, 20.7_

  - [x]* 18.2 Write property test for flow navigation
    - **Property 38: Flow navigation traverses next and back consistently**
    - **Validates: Requirements 20.4**

- [ ] 19. Rulers, guides, and measurement
  - [ ] 19.1 Implement guides and measurement
    - Drag-from-ruler to create guides; move/remove guides with coordinate readout; snap-to-guide; measure-modifier edge distances between layers and to the parent frame; pixel-preview at 1x/2x; selection size readout during resize
    - _Requirements: 21.1, 21.2, 21.3, 21.4, 21.5, 21.6, 21.7_

  - [x]* 19.2 Write property test for guide create/remove and snapping
    - **Property 39: Guide create/remove round-trips and snapping picks the nearest within threshold**
    - **Validates: Requirements 21.1, 21.2, 21.3**

  - [x]* 19.3 Write property test for measurement distances
    - **Property 40: Measurement equals the signed edge gap**
    - **Validates: Requirements 21.4, 21.5**

- [ ] 20. Export and slices
  - [ ] 20.1 Implement `IExportRenderService`, slice tool, and export UI
    - Per-layer export settings (format/scale-or-size/suffix); multi-asset export naming layerName+suffix; slice tool and slice-bounds export; frame export clipped to bounds; selection/page export; vector SVG/PDF preserving paths/text/gradients with reported rasterize fallback; scale presets and custom scales
    - _Requirements: 22.1, 22.2, 22.3, 22.4, 22.5, 22.6, 22.7, 22.8_

  - [x]* 20.2 Write property test for export naming, sizing, and slice bounds
    - **Property 41: Export naming and sizing follow the settings and slice bounds**
    - **Validates: Requirements 22.1, 22.2, 22.4, 22.8**

- [ ] 21. Tool system, contextual toolbar, and shortcuts
  - [ ] 21.1 Implement the tool controller, contextual toolbar, and shortcuts
    - Selectable tools (move/scale/frame/shapes/pen/pencil/text/hand/comment/slice) with cursors; return-to-move after primary action unless locked; contextual toolbar reflecting selection/tool; Figma-consistent shortcuts (tools, group/ungroup, frame selection, booleans, toggle UI, zoom presets, nudge); shortcut reference; command-palette parity via the Studio command registry
    - _Requirements: 23.1, 23.2, 23.3, 23.4, 23.5, 23.6, 23.7_

  - [x]* 21.2 Write property test for tool activation and command equivalence
    - **Property 42: Tool activation and command equivalence**
    - **Validates: Requirements 23.2, 23.3, 23.7**

- [ ] 22. Collaboration extensions
  - [ ] 22.1 Implement cursor chat, reactions, and spotlight
    - Cursor-chat messages next to cursors with auto-clear; emoji reactions animated at the cursor; spotlight-me offering follow; participant avatars with follow/jump; authorization to commenter+ same-org; strictly ephemeral over the awareness channel (never persisted)
    - _Requirements: 24.1, 24.2, 24.3, 24.4, 24.5, 24.6_

  - [x]* 22.2 Write property test for ephemeral cursor chat/reactions
    - **Property 43: Cursor chat and reactions are ephemeral**
    - **Validates: Requirements 24.6**

- [ ] 23. Terraform generation interop
  - [ ] 23.1 Implement the generation-invariance projection and guard
    - Generate from the `resource` layer projection only; ignore visual layers and non-container visual nesting; preserve infrastructure container relationships; ensure design-only properties never affect output; import creates resource layers on the current page without removing visual layers unless replacing
    - _Requirements: 26.1, 26.2, 26.3, 26.4, 26.5, 26.6_

  - [x]* 23.2 Write property test for generation invariance
    - **Property 46: Generation ignores visual layers and is invariant to design-only properties**
    - **Validates: Requirements 26.1, 26.2, 26.3, 26.5**

- [ ] 24. Accessibility and SVG security
  - [ ] 24.1 Implement accessibility affordances and SVG sanitization
    - Keyboard operability for tools, tree traversal, move/resize, text editing, and opening properties; accessible names conveying layer name + kind; visible focus indicators; field/error association; `SvgSanitizer` stripping active script, event-handler attributes, and executable external references on render and export
    - _Requirements: 27.4, 27.5, 27.6_

  - [x]* 24.2 Write property test for accessible names
    - **Property 47: Layer accessible names convey name and kind**
    - **Validates: Requirements 27.5**

  - [x]* 24.3 Write property test for SVG injection safety
    - **Property 48: SVG output is injection-safe**
    - **Validates: Requirements 27.6**

- [ ] 25. Checkpoint - backend and pure client core complete
  - Ensure all backend tests and the pure client-core property tests pass; confirm generation invariance holds; ask the user if questions arise.

- [ ] 26. API surface and service wiring
  - [ ] 26.1 Implement controllers and wire the client
    - `DesignDocumentController` (pages/layers/document CRUD), `StyleVariableController`, `AssetController` (upload/fetch), and `ExportController`; wire the Layer document, tools, panels, prototype/present mode, and export UI to the API clients and the Studio realtime channel; translate domain/validation/authz/quota errors into structured responses without stack traces
    - _Requirements: 25.1, 25.6, 27.8_

- [ ] 27. End-to-end integration and tests
  - [ ]* 27.1 Extend the Playwright E2E suite with design flows
    - Draw shapes/vectors, add/format text, apply fills/strokes/effects, build an Auto Layout frame with constraints, create styles/variables and switch modes, make a component with properties/variants and swap an instance, wire a prototype and run Present Mode, manage pages, export assets, and verify Terraform generation is unchanged when visual layers are added
    - _Requirements: 10.1, 16.3, 17.5, 18.2, 19.5, 20.1, 22.2, 26.1_

  - [ ]* 27.2 Add integration tests for assets, export, sanitization, RLS, and legacy compatibility
    - Asset upload/validation/limits, server-side raster/vector export with fallback, end-to-end SVG sanitization, cross-org RLS for the new tables, and legacy-design load plus legacy-designer save-without-destruction
    - _Requirements: 27.7, 22.7, 27.6, 25.1, 25.3, 25.4_

  - [ ]* 27.3 Add performance tests for the scene renderer
    - ≥30 FPS pan/zoom at 5000 mixed layers, single-property re-render scope, near-viewport virtualization, and large-frame Auto Layout reflow budget
    - _Requirements: 27.1, 27.2, 27.3_

- [ ] 28. Final checkpoint - ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for a faster MVP; they are test tasks (property, integration, E2E, and performance) and are not implemented as part of core delivery.
- Each task references specific requirements for traceability; each property test references a single design property.
- Property-based tests use FsCheck (backend) and fast-check (frontend), minimum 100 iterations, tagged `Feature: figma-grade-canvas, Property {number}: {property_text}`.
- This feature reuses `visual-infra-studio`'s canvas viewport, CRDT transport, presence/follow/locks, undo/redo, command palette, theming, comments/review, versioning/branching, permissions/sharing/quotas/audit, and HCL generation/import; those are integration points, not re-implementation.
- Terraform generation must remain invariant to all design-only data (Property 46); the generation-invariance guard (task 23) is a hard gate at the backend checkpoint.
- Checkpoints ensure incremental validation at the backend/core boundary and at completion.

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1", "3.1", "4.1"] },
    { "id": 1, "tasks": ["1.2", "1.3", "3.2", "3.3", "3.4", "3.5", "3.6", "5.1", "6.1", "7.1", "8.1"] },
    { "id": 2, "tasks": ["2.1", "2.2", "5.2", "6.2", "6.3", "7.2", "7.3", "8.2", "8.3", "8.4", "8.5", "8.6", "9.1", "9.2", "10.1", "12.1"] },
    { "id": 3, "tasks": ["2.3", "2.4", "9.3", "9.4", "9.5", "9.6", "9.7", "10.2", "10.3", "10.4", "10.5", "10.6", "11.1", "12.2", "13.1", "14.1", "15.1", "16.1", "19.1", "20.1", "21.1", "22.1", "23.1", "24.1"] },
    { "id": 4, "tasks": ["11.2", "11.3", "12.3", "12.4", "13.2", "13.3", "14.2", "15.2", "15.3", "16.2", "16.3", "16.4", "16.5", "17.1", "19.2", "19.3", "20.2", "21.2", "22.2", "23.2", "24.2", "24.3"] },
    { "id": 5, "tasks": ["17.2", "18.1"] },
    { "id": 6, "tasks": ["18.2", "25"] },
    { "id": 7, "tasks": ["26.1"] },
    { "id": 8, "tasks": ["27.1", "27.2", "27.3"] },
    { "id": 9, "tasks": ["28"] }
  ]
}
```
