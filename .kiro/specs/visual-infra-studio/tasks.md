# Implementation Plan: Visual Infra Studio

## Overview

This plan implements Visual Infra Studio as a superset of the existing React Flow designer, following the platform's Clean Architecture on the backend (.NET: Domain, Application, Infrastructure, Api) and React + TypeScript on the frontend. Work proceeds bottom-up: domain/persistence and pure server logic first (generation, import, components, versioning, branching, permissions), then realtime and controller wiring, then the client canvas engine, collaboration, panels, and finally end-to-end integration.

Backend property tests use FsCheck + xUnit; frontend property tests use fast-check + Vitest. Each property test runs a minimum of 100 iterations and is tagged with a comment of the form `Feature: visual-infra-studio, Property {number}: {property_text}`. Each property test maps to exactly one correctness property from the design.

## Tasks

- [x] 1. Backend domain entities and org-scoped persistence foundation
  - [x] 1.1 Define Studio domain entities in the Domain layer
    - Add `Component`, `ComponentInstance`, `ComponentVariant`, `Library`, `LibraryVersion`, `DesignVersion`, `DesignBranch`, `DesignComment`, `CommentReply`, `DesignCollaborator`, `ShareLink`, `PluginInstallation`, `ReviewState`, `PlanQuota`, and the `DesignRole`/`LibraryScope`/`ReviewStatus` enums
    - Every entity carries `OrganizationId`; instances store sparse `OverridesJson`; versions/branches store full `SnapshotJson`
    - Keep existing `InfraDesign`/`DesignNode`/`DesignEdge` unchanged; add additive `EdgeType` distinction (reference vs dependency)
    - _Requirements: 23.1, 23.2, 23.3, 23.5_

  - [x] 1.2 Add EF Core configuration, migration, and RLS policies
    - Map new entities with snake_case columns per existing conventions
    - Create a migration mirroring `EnableRowLevelSecurity` adding org-scoped RLS policies for every new table
    - Configure cascade delete so removing a Design removes its nodes, edges, versions, branches, comments, instances, and collaborators in one transaction
    - Enforce unique Terraform resource name per Design at the model/index level
    - _Requirements: 21.1, 23.4, 23.6, 23.7_

  - [ ]* 1.3 Write property test for save-then-load round-trip
    - **Property 51: Save-then-load round-trips a design**
    - **Validates: Requirements 23.1, 23.3, 23.5, 23.7**

  - [ ]* 1.4 Write property test for orphan-free deletion
    - **Property 52: Design deletion leaves no orphans**
    - **Validates: Requirements 23.6**

- [x] 2. Terraform generation (extend `HclGenerator`)
  - [x] 2.1 Extend `HclGenerator` with file separation, dependencies, secrets, module, and partial modes
    - Split output into `main.tf`, `variables.tf`, `outputs.tf`, `providers.tf`, `terraform.tf`
    - Emit `depends_on` for dependency-typed edges; keep interpolation for reference edges
    - Extract schema-sensitive properties into `variable { sensitive = true }` with no literal
    - Add `HclGenerationOptions` (module packaging, backend config, separate files); partial generation with per-node unresolved-required warnings
    - Route all user string values through `EscapeHclString` + identifier validation
    - _Requirements: 7.1, 7.2, 7.3, 7.4, 7.5, 7.9, 7.10, 7.11, 27.1, 27.2_

  - [x] 2.2 Implement `TerraformFormatter` for `terraform fmt` equivalence
    - Normalize indentation/alignment so generated output equals `terraform fmt`
    - _Requirements: 7.6_

  - [x] 2.3 Implement per-resource generation view
    - Add `GenerateForNode` returning the HCL block for a single node identical to its block in full output
    - _Requirements: 7.8_

  - [x]* 2.4 Write property test for one-block-per-node with correct references
    - **Property 16: Generation emits one resource block per node with correct references**
    - **Validates: Requirements 7.1, 7.3, 7.4**

  - [x]* 2.5 Write property test for sensitive-property extraction
    - **Property 17: Sensitive properties become sensitive variables, never literals**
    - **Validates: Requirements 7.5, 27.2**

  - [x]* 2.6 Write property test for `terraform fmt` stability
    - **Property 18: Generated output is `terraform fmt`-stable**
    - **Validates: Requirements 7.6, 8.8**

  - [x]* 2.7 Write property test for partial generation warnings
    - **Property 19: Partial generation preserves valid nodes and warns on unresolved**
    - **Validates: Requirements 7.11**

  - [ ]* 2.8 Write property test for per-resource view equivalence
    - **Property 20: Per-resource view matches the full generation**
    - **Validates: Requirements 7.8**

  - [x]* 2.9 Write property test for injection-safe generation
    - **Property 49: Generation is injection-safe**
    - **Validates: Requirements 27.1, 27.5**

- [x] 3. Terraform import and round-trip (`ITerraformImporter`)
  - [x] 3.1 Implement `HclParser` and `TerraformImporter`
    - Parse HCL into an intermediate config model; map each `resource` block to a `DesignNode`
    - Map interpolations and `depends_on` to `DesignEdge`s; preserve unrecognized types as generic nodes flagged unrecognized
    - On syntactically invalid HCL, return a located `ParseError` and produce no nodes/edges
    - _Requirements: 8.1, 8.2, 8.3, 8.4, 8.5_

  - [x] 3.2 Implement canonical pretty-printer
    - Add `PrettyPrint(nodes, edges)` producing canonical HCL suitable for re-import
    - _Requirements: 8.8_

  - [ ]* 3.3 Write property test for generate-then-import round-trip
    - **Property 21: Generate-then-import round-trips to an equivalent design**
    - **Validates: Requirements 8.1, 8.2, 8.3, 8.6**

  - [ ]* 3.4 Write property test for unrecognized-type import
    - **Property 22: Unrecognized resource types import as raw-preserving generic nodes**
    - **Validates: Requirements 8.4**

  - [ ]* 3.5 Write property test for invalid-HCL abort
    - **Property 23: Invalid HCL aborts import with no partial state**
    - **Validates: Requirements 8.5**

- [x] 4. Component and library service (`IComponentLibraryService`)
  - [x] 4.1 Implement `ComponentLibraryService`
    - Create component from nodes/edges/config; place instance; propagate definition updates skipping overridden properties; reset overrides; publish versioned library entry (team/org scope); notify consumers via outbox/notifications
    - Effective config = definition merged with sparse overrides
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5, 11.7, 11.8_

  - [ ]* 4.2 Write property test for override-aware propagation
    - **Property 28: Component updates propagate only to non-overridden properties**
    - **Validates: Requirements 11.3, 11.4**

  - [ ]* 4.3 Write property test for reset-overrides idempotence
    - **Property 29: Reset overrides yields a freshly-placed instance (idempotence)**
    - **Validates: Requirements 11.5, 11.10**

- [x] 5. Versioning, autosave, branching, and merge
  - [x] 5.1 Implement version/autosave/restore in `StudioDesignService`
    - Record `DesignVersion` on manual/named save; autosave snapshot semantics; restore replaces state and records a restore version; history ordering
    - _Requirements: 14.1, 14.2, 14.3, 14.4, 14.5, 14.6_

  - [ ]* 5.2 Write property test for snapshot fidelity
    - **Property 35: Snapshot fidelity — restore then generate equals generate from snapshot**
    - **Validates: Requirements 14.6**

  - [ ]* 5.3 Write property test for reverse-chronological history
    - **Property 36: Version history is reverse-chronological**
    - **Validates: Requirements 14.4**

  - [x] 5.4 Implement `BranchMergeService`
    - Create branch from source version; three-way diff (added/removed/changed/unchanged) keyed by node id; three-way merge combining non-conflicts and flagging conflicts; block completion until resolved; record merged version on target
    - _Requirements: 15.1, 15.2, 15.3, 15.4, 15.5, 15.6_

  - [ ]* 5.5 Write property test for branch isolation
    - **Property 37: Branch edits are isolated**
    - **Validates: Requirements 15.1, 15.2**

  - [ ]* 5.6 Write property test for diff partition
    - **Property 38: Diff partitions nodes into added, removed, changed, and unchanged**
    - **Validates: Requirements 15.3**

  - [ ]* 5.7 Write property test for conflict-blocking merge
    - **Property 39: Merge combines non-conflicts, flags conflicts, and blocks until resolved**
    - **Validates: Requirements 15.4, 15.5, 15.6**

- [x] 6. Permissions, sharing, and quotas
  - [x] 6.1 Implement access-decision predicates, `ShareLinkService`, and `QuotaService`
    - Org-isolation decision (cross-org behaves as not-found); role lattice (viewer < commenter < editor < admin); share-link token/revocation/expiry/role evaluation with unguessable tokens; quota checks naming the exceeded limit
    - _Requirements: 21.1, 21.2, 21.3, 21.4, 21.5, 21.6, 21.7, 21.8, 21.9, 21.10, 21.11, 22.6, 25.1, 25.2, 27.3, 27.4_

  - [ ]* 6.2 Write property test for org isolation
    - **Property 43: Org isolation hides cross-organization designs**
    - **Validates: Requirements 21.1, 21.2**

  - [ ]* 6.3 Write property test for the role lattice
    - **Property 44: Role capabilities follow the viewer < commenter < editor < admin lattice**
    - **Validates: Requirements 21.3, 21.4, 21.5, 21.6, 21.7**

  - [ ]* 6.4 Write property test for share-link access
    - **Property 45: Share-link access matches its token, revocation, expiry, and role**
    - **Validates: Requirements 21.8, 21.9, 21.10, 21.11, 27.3, 27.4**

  - [ ]* 6.5 Write property test for quota enforcement
    - **Property 46: Quota enforcement rejects exactly the actions that exceed a limit**
    - **Validates: Requirements 22.6, 25.1, 25.2**

- [x] 7. Comments, review flow, audit, and telemetry
  - [x] 7.1 Implement comments/replies/resolve and review state machine
    - Anchored threads; chronological replies; resolve/reopen; submit-for-review; approve/change-request transitions; commenter-access gating
    - _Requirements: 13.1, 13.2, 13.4, 13.5, 13.6, 13.7, 13.8, 13.9_

  - [ ]* 7.2 Write property test for reply ordering and resolve/reopen
    - **Property 33: Replies are chronological and resolve/reopen round-trips**
    - **Validates: Requirements 13.2, 13.4, 13.5**

  - [ ]* 7.3 Write property test for review-state rules
    - **Property 34: Review state follows the reviewer approval rules**
    - **Validates: Requirements 13.6, 13.7, 13.8**

  - [x] 7.4 Implement audit logging and telemetry with secret scrubbing
    - Emit audit entries (actor/action/target/org/timestamp) for create/update/delete/share/export/plugin actions; emit telemetry for open/save/generate/export/collab events; scrub secret/credential property values from payloads
    - _Requirements: 25.3, 25.4_

  - [ ]* 7.5 Write property test for secret-free telemetry
    - **Property 47: Telemetry never contains secret values**
    - **Validates: Requirements 25.4**

- [x] 8. Realtime collaboration backend
  - [x] 8.1 Implement `CollaborationService` and `CollabBridge` WebSocket
    - Follow the existing `TerminalBridge`/`WebSocketStream` pattern: authenticate WS, authorize ≥ commenter + same-org; relay CRDT ops and presence via Redis pub/sub; presence hash with per-member TTL heartbeat and ≤5s expiry on leave/disconnect
    - _Requirements: 12.1, 12.9, 12.10, 24.1, 24.2, 24.3, 24.6, 27.7_

  - [ ]* 8.2 Write integration test for join/leave presence lifecycle
    - Verify channel join records presence and leave/disconnect removes it within 5s; authz restricted to commenter+ same-org
    - _Requirements: 24.1, 24.2, 24.3, 12.9_

- [x] 9. Plugin registry and capability broker (backend)
  - [x] 9.1 Implement `PluginRegistryService` and capability broker
    - Org-scoped install/uninstall/list; capability broker grants only explicitly permitted capabilities and audits denials
    - _Requirements: 16.5, 16.7, 16.8, 27.6_

  - [ ]* 9.2 Write property test for least-privilege capabilities
    - **Property 50: Plugin capabilities are least-privilege**
    - **Validates: Requirements 16.5, 27.6**

- [x] 10. Studio API surface and service wiring
  - [x] 10.1 Implement `StudioController` and `ShareLinkController`
    - Expose `/api/v1/studio/*` endpoints wiring generation, import, components/libraries, versioning/branching, permissions/sharing, comments/review, quotas, plugins, and export orchestration; preserve `/api/v1/designer/*` behavior via shared `IStudioDesignService`
    - Translate domain/validation/authz/quota errors into structured responses without stack traces
    - _Requirements: 21.2, 25.6, 23.7_

  - [ ]* 10.2 Write integration tests for Studio endpoints
    - Cover cross-org 404, role-gated actions, quota rejection, and generate/import endpoints
    - _Requirements: 21.2, 22.6, 25.6_

- [x] 11. Checkpoint - backend complete
  - Ensure all backend tests pass, ask the user if questions arise.

- [x] 12. Client canvas engine and viewport
  - [x] 12.1 Implement `ViewportController`
    - Pan/zoom math; zoom-toward-pointer keeping the point stationary; clamp zoom to [0.1, 4.0]; fit-to-view and zoom-to-selection with ≥40-unit margin; screen/world conversions
    - _Requirements: 1.2, 1.3, 1.4, 1.5, 1.6, 1.7_

  - [x]* 12.2 Write property test for zoom stationarity and range
    - **Property 1: Zoom keeps the pointed-at point stationary and stays in range**
    - **Validates: Requirements 1.3, 1.4**

  - [x]* 12.3 Write property test for fit/zoom-to-selection margins
    - **Property 2: Fit-to-view and zoom-to-selection enclose targets with margin**
    - **Validates: Requirements 1.6, 1.7**

  - [x] 12.4 Implement virtualized renderer, minimap, rulers, and background
    - Render only near-viewport nodes; per-node memoization; minimap with viewport rectangle and click/drag-to-pan; optional rulers; dots/grid background scaling with zoom
    - _Requirements: 1.1, 1.8, 1.9, 1.10, 1.11, 22.2, 22.4_

  - [x] 12.5 Implement canvas-state persistence and restore
    - Persist viewport/background/grid/z-order/groups additively into `CanvasJson`; restore on open with fit-to-view fallback
    - _Requirements: 1.12, 1.13_

- [x] 13. Snapping, alignment, and arrangement
  - [x] 13.1 Implement `SnapEngine` and arrangement commands
    - Grid snapping; smart alignment guides (≤4 units); equal-spacing indicators; 1-unit and 10-unit nudge; align/distribute/z-order commands
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6, 2.7, 2.8, 2.9_

  - [x]* 13.2 Write property test for grid snapping
    - **Property 3: Grid snapping yields the nearest grid multiple**
    - **Validates: Requirements 2.1**

  - [x]* 13.3 Write property test for nudge
    - **Property 4: Nudge moves selection by exactly the nudge amount on one axis**
    - **Validates: Requirements 2.5, 2.6**

  - [x]* 13.4 Write property test for alignment
    - **Property 5: Alignment makes the selected coordinate equal across the selection**
    - **Validates: Requirements 2.7**

  - [x]* 13.5 Write property test for distribution
    - **Property 6: Distribution produces equal gaps and preserves endpoints**
    - **Validates: Requirements 2.8**

  - [x]* 13.6 Write property test for z-order
    - **Property 7: Z-order operations are order-preserving permutations**
    - **Validates: Requirements 2.9**

- [x] 14. Selection model
  - [x] 14.1 Implement `SelectionModel`
    - Single/additive/marquee selection, additive marquee, select-all, escape/empty-click clear, selection bounding box
    - _Requirements: 3.1, 3.2, 3.3, 3.4, 3.5, 3.6, 3.7, 3.8_

  - [x]* 14.2 Write property test for selection set operations
    - **Property 8: Selection operations match their set definitions**
    - **Validates: Requirements 3.1, 3.2, 3.3, 3.4, 3.5, 3.6, 3.7**

- [x] 15. Resource palette
  - [x] 15.1 Implement palette with search, categories, favorites, recents, and keyboard operation
    - Group resource types by category from the schema endpoint; case-insensitive filter over display name/type/category; drag preview with copy effect; favorites group; bounded/deduplicated recents (≤12, recency-ordered); full keyboard traversal and placement
    - _Requirements: 4.1, 4.2, 4.3, 4.6, 4.7, 4.8, 4.9_

  - [ ]* 15.2 Write property test for palette search
    - **Property 9: Palette search returns exactly the case-insensitive matches**
    - **Validates: Requirements 4.2**

  - [x] 15.3 Implement node placement with unique names and schema defaults
    - On drop or keyboard placement, create a node with a unique Terraform name matching `^[a-z][a-z0-9_]*$` and config initialized to schema defaults
    - _Requirements: 4.4, 4.5, 23.4_

  - [ ]* 15.4 Write property test for unique names and defaults
    - **Property 10: Placed nodes have unique valid names and schema defaults**
    - **Validates: Requirements 4.4, 4.5, 23.4**

  - [ ]* 15.5 Write property test for recents list
    - **Property 11: Recents is a bounded, deduplicated, recency-ordered list**
    - **Validates: Requirements 4.8**

- [x] 16. Nodes, edges, connections, and containers
  - [x] 16.1 Implement typed node/handle rendering and edge creation rules
    - Render style/icon/label and handles from schema; create edge iff target type is in source's allowed targets, source ≠ target, and no same-type edge exists; derive edge type from the relationship; reject with message otherwise
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.5, 5.6, 5.7_

  - [ ]* 16.2 Write property test for edge creation rules
    - **Property 12: Edge creation obeys allowance, uniqueness, and no self-loops**
    - **Validates: Requirements 5.3, 5.4, 5.5, 5.6, 5.7**

  - [x] 16.3 Implement node/edge deletion with graph consistency
    - Deleting a node removes exactly incident edges; deleting an edge keeps endpoints; never leave dangling edges
    - _Requirements: 5.8, 5.9_

  - [ ]* 16.4 Write property test for deletion consistency
    - **Property 13: Deletion preserves graph consistency**
    - **Validates: Requirements 5.8, 5.9**

  - [x] 16.5 Implement container nesting, movement, and deletion semantics
    - Drop-inside sets parent; drag-outside clears parent; moving a container translates descendants by the same delta; reject cycles; cascade vs reassign on container delete; expose parent relationship to generation
    - _Requirements: 6.1, 6.2, 6.3, 6.4, 6.5, 6.6, 6.7, 6.8_

  - [ ]* 16.6 Write property test for containment consistency
    - **Property 14: Containment structure stays consistent and acyclic**
    - **Validates: Requirements 6.2, 6.3, 6.4, 6.5**

  - [ ]* 16.7 Write property test for container deletion
    - **Property 15: Container deletion cascades or reassigns consistently**
    - **Validates: Requirements 6.6, 6.7**

- [x] 17. Resource property forms
  - [x] 17.1 Implement schema-driven property forms
    - One control per schema property across all types (text/number/boolean/select/multi-select/map/list/CIDR/JSON); enum restriction; defaults; inline validation; required/optional distinction; sensitive masking; add/remove repeatable blocks; reference controls filtered by node type
    - _Requirements: 10.1, 10.2, 10.3, 10.4, 10.5, 10.6, 10.7, 10.8, 10.9_

  - [ ]* 17.2 Write property test for enum and reference controls
    - **Property 26: Enum controls reject non-member values and reference controls filter by type**
    - **Validates: Requirements 10.3, 10.9**

  - [ ]* 17.3 Write property test for repeatable-block round-trip
    - **Property 27: Repeatable blocks add/remove round-trip**
    - **Validates: Requirements 10.8**

- [x] 18. CRDT collaboration client
  - [x] 18.1 Implement CRDT document and `CollabClient`
    - Yjs document (nodes/edges/canvas maps, nested config maps); connect over `CollabBridge`; apply local/remote ops; offline queue with lossless reconnect merge; presence channel (cursor/selection/follow); node locking refusing non-owner mutations
    - _Requirements: 12.1, 12.2, 12.3, 12.4, 12.5, 12.7, 12.8, 24.4, 24.5_

  - [ ]* 18.2 Write property test for convergence
    - **Property 30: Concurrent editing converges deterministically (confluence)**
    - **Validates: Requirements 12.4, 12.5, 12.8, 24.4, 24.5**

  - [ ]* 18.3 Write property test for follow mode
    - **Property 31: Follow mode matches the followed viewport**
    - **Validates: Requirements 12.6**

  - [ ]* 18.4 Write property test for node locking
    - **Property 32: Locked nodes reject edits from non-owners**
    - **Validates: Requirements 12.7**

- [x] 19. Undo and redo
  - [x] 19.1 Implement per-user undo/redo manager
    - Record operations; undo/redo stacks; new op after undo clears redo; retain ≥50 operations; scope undo to the local client's origin via `Y.UndoManager`
    - _Requirements: 20.1, 20.2, 20.3, 20.4, 20.5, 20.6, 20.7_

  - [ ]* 19.2 Write property test for undo round-trip
    - **Property 40: Undo restores the prior state (round-trip)**
    - **Validates: Requirements 20.1, 20.2, 20.5, 20.6**

  - [ ]* 19.3 Write property test for redo-history clearing
    - **Property 41: A new operation after undo clears the redo history**
    - **Validates: Requirements 20.3, 20.4**

  - [ ]* 19.4 Write property test for collaborative undo scoping
    - **Property 42: Collaborative undo is scoped to the acting participant**
    - **Validates: Requirements 20.7**

- [x] 20. Auto-layout
  - [x] 20.1 Implement auto-layout adapter
    - Reposition nodes minimizing edge crossings while preserving containment; arrange children within container bounds; support top-to-bottom/left-to-right/radial; record as a single undoable operation; change positions only
    - _Requirements: 18.1, 18.2, 18.3, 18.4, 18.5, 18.6_

  - [ ]* 20.2 Write property test for layout position-only invariant
    - **Property 48: Auto-layout changes only positions**
    - **Validates: Requirements 18.2, 18.6**

- [x] 21. Panels, command system, and validation surface
  - [x] 21.1 Implement command palette, context menus, and keyboard shortcuts
    - Searchable command list with shortcuts; command dispatch in design context; target-specific context menus; shortcuts for save/undo/redo/delete/select-all/fit-to-view/zoom-in/zoom-out/open-command-palette
    - _Requirements: 19.4, 19.5, 19.6, 19.7_

  - [x] 21.2 Implement comments and version-history panels
    - Comment markers/threads/replies/resolve UI; mention notifications; version history list (reverse-chronological), restore action, and non-blocking autosave-failure indicator
    - _Requirements: 13.1, 13.3, 14.4, 14.5, 14.7_

  - [x] 21.3 Implement validation/cost/policy panels and node status marking
    - Request schema validation and `terraform validate`; mark nodes invalid/warned; annotate cost per node; show policy failures with node + policy id; retain last state when validation service unavailable; show selected node's error list
    - _Requirements: 9.1, 9.2, 9.3, 9.4, 9.5, 9.6, 9.7_

  - [ ]* 21.4 Write property test for schema validation reporting
    - **Property 24: Schema validation reports exactly the missing-required and rule-violating properties**
    - **Validates: Requirements 9.1**

  - [ ]* 21.5 Write property test for node status marking
    - **Property 25: Node validation status matches its diagnostics**
    - **Validates: Requirements 9.3**

- [x] 22. Theming, localization, and accessibility
  - [x] 22.1 Implement design tokens, light/dark themes, and i18n catalog
    - Token-based styling applied across surfaces; light/dark themes with OS-preference default; externalize user-facing text through a message catalog; loading and empty states
    - _Requirements: 19.1, 19.2, 19.3, 25.5, 25.7_

  - [x] 22.2 Implement accessibility affordances
    - Keyboard operation for place/select/move/connect/open-properties; accessible node names conveying label + type; visible focus indicators; field/error association; logical focus order
    - _Requirements: 26.1, 26.2, 26.3, 26.5, 26.6_

  - [ ]* 22.3 Write property test for node accessible names
    - **Property 53: Node accessible names convey label and type**
    - **Validates: Requirements 26.2**

  - [ ]* 22.4 Write property test for theme token contrast
    - **Property 54: Theme token contrast meets 4.5:1**
    - **Validates: Requirements 26.4**

- [x] 23. Import/export interoperability and plugin sandbox host
  - [x] 23.1 Implement export orchestration and plugin sandbox host
    - Export to workspace, VCS (async with completion status), archive, and image (PNG/SVG/PDF); account-scan and state import; overwrite-conflict abort reporting conflicting files; import replace/merge prompt; blueprint gallery population; variant switching; sandboxed iframe/worker plugin host with capability-gated `postMessage` broker and time budget
    - _Requirements: 8.7, 11.6, 11.9, 16.1, 16.2, 16.3, 16.4, 16.6, 16.8, 17.1, 17.2, 17.3, 17.4, 17.5, 17.6, 17.7, 17.8_

  - [ ]* 23.2 Write integration tests for export targets and plugin isolation
    - Workspace/VCS/archive/image/account-scan/state export paths, overwrite-conflict abort, and plugin network/storage/DOM denial with org-scoped availability
    - _Requirements: 17.1, 17.2, 17.7, 16.4, 16.7_

- [x] 24. End-to-end integration and wiring
  - [x] 24.1 Wire the Studio client to `StudioController` and `CollabBridge`
    - Connect canvas engine, CRDT client, panels, and command system to API clients and the realtime channel; integrate live code pane debounced regeneration (≤500ms) and autosave (≤1/5s)
    - _Requirements: 7.7, 22.5, 12.1_

  - [ ]* 24.2 Extend the Playwright E2E suite with Studio flows
    - Create design, place/connect nodes, generate/preview HCL, co-edit with a collaborator, comment/review, branch/merge, and export
    - _Requirements: 12.1, 13.1, 15.4, 17.3_

  - [ ]* 24.3 Add integration tests for external services and RLS
    - `terraform validate`, Infracost, OPA, provider-schema hot update, library publish + consumer notification, and database-layer RLS cross-org enforcement
    - _Requirements: 9.2, 9.4, 9.5, 10.10, 11.7, 11.8, 21.1_

- [x] 25. Final checkpoint - ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for a faster MVP; they are test tasks (property, integration, and E2E) and are not implemented as part of core delivery.
- Each task references specific requirements for traceability; each property test references a single design property.
- Property-based tests use FsCheck (backend) and fast-check (frontend), minimum 100 iterations, tagged `Feature: visual-infra-studio, Property {number}: {property_text}`.
- Checkpoints ensure incremental validation at the backend/frontend boundary and at completion.
- The design's Correctness Properties section drives the property tests; example, integration, performance, accessibility, and E2E tests cover behavior that is not universally quantified.

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1", "2.1", "2.2", "12.1", "13.1", "14.1", "22.1"] },
    { "id": 1, "tasks": ["1.2", "2.3", "2.4", "2.5", "2.6", "2.7", "2.9", "3.1", "4.1", "5.1", "5.4", "6.1", "7.1", "7.4", "9.1", "12.2", "12.3", "12.4", "12.5", "13.2", "13.3", "13.4", "13.5", "13.6", "14.2", "15.1", "16.1", "17.1"] },
    { "id": 2, "tasks": ["1.3", "1.4", "2.8", "3.2", "3.3", "3.4", "3.5", "4.2", "4.3", "5.2", "5.3", "5.5", "5.6", "5.7", "6.2", "6.3", "6.4", "6.5", "7.2", "7.3", "7.5", "8.1", "9.2", "15.2", "15.3", "15.5", "16.2", "16.3", "16.5", "17.2", "17.3", "18.1", "20.1", "21.1", "21.2", "21.3", "22.2", "22.4"] },
    { "id": 3, "tasks": ["8.2", "10.1", "15.4", "16.4", "16.6", "16.7", "18.2", "18.3", "18.4", "19.1", "20.2", "21.4", "21.5", "22.3", "23.1"] },
    { "id": 4, "tasks": ["10.2", "19.2", "19.3", "19.4", "23.2", "24.1"] },
    { "id": 5, "tasks": ["24.2", "24.3"] }
  ]
}
```
