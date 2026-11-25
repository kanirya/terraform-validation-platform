# Requirements Document

## Introduction

**Visual Infra Studio** is a professional, real-time collaborative, drag-and-drop visual design environment for cloud infrastructure — a "Figma for infrastructure." Users design cloud architectures (primarily AWS, with an extensible provider model) on an infinite, zoomable, pannable canvas, and the system generates production-quality Terraform (HCL) code bidirectionally. The experience is intended to rival Figma in polish and depth: multiplayer collaboration, reusable component and design-system libraries, an assets/plugins ecosystem, versioning and branching, comments and review flows, and rich export.

### Relationship to the Existing Designer

Visual Infra Studio is a **superset** that evolves — and ultimately supersedes — the existing basic React Flow-based designer. The current implementation provides a strong foundation that this feature builds on rather than discards:

- **Frontend:** `packages/frontend/src/pages/InfraDesignerPage.tsx`, `packages/frontend/src/components/infra-designer/*` (`ServicePalette`, `PropertiesPanel`, `AwsResourceNode`), and `packages/frontend/src/api/designer.ts` already deliver single-user drag-drop, a categorized palette, a properties panel driven by resource schemas, live code preview, 30-second autosave, and Delete/Ctrl+S shortcuts.
- **Backend:** `src/TerraformValidation.Api/Controllers/InfraDesignerController.cs`, `InfraDesignerService`, `IHclGenerator`/`HclGenerator`, `IResourceSchemaProvider`/`ResourceSchemaProvider`, and the `InfraDesign` entity (with `canvasJson`, `DesignNode`, `DesignEdge` DTOs) expose `/api/v1/designer/*` endpoints for design CRUD, generate, validate, export, and schemas.
- **Existing spec:** `.kiro/specs/visual-infra-designer/requirements.md` describes the basic designer. This new `visual-infra-studio` spec is a far more ambitious superset that preserves compatibility with existing designs and APIs where practical, while adding collaboration, libraries, branching, plugins, and commercial-readiness capabilities.

### Platform Foundation

The feature is built on the existing platform stack: a .NET backend (EF Core + PostgreSQL, Redis, PostgreSQL Row-Level Security for multi-tenant org isolation, transactional outbox, SignalR/WebSocket realtime), a React + TypeScript frontend (Vite), and a Tauri desktop shell. Terraform execution via Docker/LocalStack, Infracost cost estimation, OPA policy evaluation, and an `AwsResourceScanner` for live account import already exist and are surfaced within the Studio.

### Non-Binding Library Notes

Where helpful, the acceptance criteria reference candidate libraries as **non-binding** implementation notes for the design phase to finalize: React Flow / @xyflow (canvas), Yjs (CRDT), Zustand (state), dnd-kit (drag-drop), Radix UI (primitives), Framer Motion (interactions), Monaco (HCL editor), and Liveblocks or y-websocket (collaboration transport). These are candidates only; requirements capture capabilities and testable behavior, not implementation mandates.

---

## Glossary

- **Studio**: The Visual Infra Studio application, comprising the Canvas, panels, and supporting services. Used as the primary system name in acceptance criteria unless a more specific subsystem applies.
- **Canvas**: The infinite, zoomable, pannable two-dimensional workspace on which infrastructure diagrams are drawn.
- **Viewport**: The visible rectangular region of the Canvas at a given pan offset and zoom level.
- **Node**: A visual element on the Canvas representing a single infrastructure resource (e.g., an `aws_instance`) or a container.
- **Container**: A Node that visually and logically holds child Nodes (e.g., a VPC containing subnets). Also called a Region when representing an availability zone or logical grouping.
- **Edge**: A visual connection between two Nodes representing a reference, dependency, or relationship between resources.
- **Handle**: A connection point (port) on a Node from which an Edge originates or terminates.
- **Palette**: The searchable catalog of resource types available to drag onto the Canvas.
- **Resource Schema**: The typed definition of a resource's properties, defaults, validation rules, allowed edge targets, and outputs, supplied by the Resource Schema System.
- **Component**: A reusable, named design unit (analogous to a Figma component) that can be instantiated multiple times.
- **Instance**: A placed occurrence of a Component on the Canvas, which may carry local Overrides.
- **Override**: A property value on an Instance that differs from its Component definition.
- **Variant**: A named alternative configuration of a Component (e.g., "public subnet" vs "private subnet").
- **Library**: A published, versioned collection of Components shared across a team or organization.
- **Blueprint**: A ready-made full-design template (e.g., "3-tier web app") available from the gallery.
- **Design**: A single saved diagram, persisted as an `InfraDesign` with its Nodes, Edges, and Canvas state.
- **Branch**: A named, divergent line of a Design's history that can be edited independently and merged.
- **Version**: A named or autosaved snapshot of a Design at a point in time.
- **Presence**: The real-time indication of which collaborators are viewing or editing a Design, including cursors and selections.
- **CRDT**: Conflict-free Replicated Data Type; the data model enabling concurrent multi-user editing without central locking.
- **Follow Mode**: A collaboration mode where one user's Viewport tracks another user's Viewport.
- **Plugin**: A third-party or first-party extension that adds nodes, panels, or behaviors, executed in a sandbox.
- **HCL**: HashiCorp Configuration Language, the syntax of Terraform configuration files.
- **Round-trip**: The property that importing generated HCL back into the Canvas produces an equivalent Design.
- **Organization / Org**: The top-level tenant boundary. All data is isolated per Organization via Row-Level Security.
- **Workspace**: A platform grouping within an Organization to which a Design may be linked for export and run workflows.
- **Share Link**: A URL granting scoped access to a Design, optionally to unauthenticated recipients.
- **Plan Quota**: A billing-plan-defined limit on a countable resource (e.g., designs, collaborators, plugin installs).
- **Command Palette**: A keyboard-invoked search interface for executing Studio commands.
- **Design Token**: A named theming value (color, spacing, radius) used to style the Studio UI consistently.

---

## Requirements

### Requirement 1: Infinite Canvas and Viewport Navigation

**User Story:** As an infrastructure architect, I want an infinite, zoomable, pannable canvas with navigation aids, so that I can design architectures of any size and move around them fluidly.

#### Acceptance Criteria

1. THE Canvas SHALL present a scrollable coordinate space with a minimum usable extent of 200000 by 200000 logical units centered on the origin.
2. WHEN a user scrolls with a pointer wheel while holding no modifier, THE Canvas SHALL pan vertically and horizontally in the direction of the scroll.
3. WHEN a user scrolls with a pointer wheel while holding the zoom modifier, or performs a trackpad pinch gesture, THE Canvas SHALL zoom toward the pointer position and keep the point under the pointer stationary.
4. THE Canvas SHALL constrain zoom to a range between 10 percent and 400 percent inclusive.
5. WHEN a user presses and drags with the middle pointer button or holds the space key and drags, THE Canvas SHALL pan by the drag delta.
6. WHEN a user activates the fit-to-view command, THE Canvas SHALL adjust pan and zoom so that all Nodes are visible within the Viewport with a margin of at least 40 logical units.
7. WHEN a user activates the zoom-to-selection command WHILE at least one Node is selected, THE Canvas SHALL adjust pan and zoom so that the selected Nodes fill the Viewport with a margin of at least 40 logical units.
8. WHILE a Design is open, THE Studio SHALL display a minimap that shows the full bounding box of all Nodes and a rectangle indicating the current Viewport.
9. WHEN a user clicks or drags within the minimap, THE Canvas SHALL pan so that the clicked location is centered in the Viewport.
10. WHERE the ruler display option is enabled, THE Studio SHALL display horizontal and vertical rulers whose measurements reflect the current pan and zoom.
11. THE Studio SHALL render a background pattern of either dots or a grid, selectable by the user, whose spacing scales with the zoom level.
12. WHEN the Viewport pan or zoom changes, THE Studio SHALL persist the resulting Viewport state to the Design's canvas state on the next save.
13. WHEN a Design is opened, THE Studio SHALL restore the last persisted Viewport state, or apply fit-to-view IF no Viewport state exists.

### Requirement 2: Snapping, Alignment Guides, and Object Arrangement

**User Story:** As a designer, I want smart snapping and alignment aids, so that I can produce clean, aligned diagrams quickly.

#### Acceptance Criteria

1. WHILE grid snapping is enabled AND a user drags a Node, THE Canvas SHALL align the Node's position to the nearest grid increment of the configured spacing.
2. WHILE a user drags a Node, THE Canvas SHALL display smart alignment guides WHEN the dragged Node's edges or center align within 4 logical units of another Node's edges or center.
3. WHEN a smart alignment guide is displayed AND the user releases the drag, THE Canvas SHALL snap the Node to the aligned position.
4. WHILE a user drags a Node near another Node, THE Canvas SHALL display equal-spacing indicators WHEN the gap between Nodes matches an existing gap within 4 logical units.
5. WHEN a user presses an arrow key WHILE one or more Nodes are selected, THE Canvas SHALL move the selected Nodes by 1 logical unit in the arrow direction.
6. WHEN a user presses an arrow key with the large-nudge modifier WHILE one or more Nodes are selected, THE Canvas SHALL move the selected Nodes by 10 logical units in the arrow direction.
7. WHEN a user invokes an alignment command (align left, right, top, bottom, center-horizontal, center-vertical) WHILE two or more Nodes are selected, THE Canvas SHALL align the selected Nodes accordingly.
8. WHEN a user invokes a distribute command (horizontal or vertical) WHILE three or more Nodes are selected, THE Canvas SHALL space the selected Nodes at equal intervals along the chosen axis.
9. WHEN a user invokes bring-to-front, send-to-back, bring-forward, or send-backward WHILE one or more Nodes are selected, THE Canvas SHALL adjust the z-order of the selected Nodes accordingly.

### Requirement 3: Selection and Multi-Selection

**User Story:** As a user, I want flexible selection tools, so that I can operate on one or many objects at once.

#### Acceptance Criteria

1. WHEN a user clicks a Node, THE Canvas SHALL set the selection to that Node and clear any prior selection.
2. WHEN a user clicks a Node WHILE holding the additive-selection modifier, THE Canvas SHALL toggle that Node's membership in the current selection.
3. WHEN a user presses and drags on empty Canvas space, THE Canvas SHALL display a marquee rectangle and select all Nodes intersecting the rectangle upon release.
4. WHEN a user drags a marquee WHILE holding the additive-selection modifier, THE Canvas SHALL add the intersecting Nodes to the existing selection rather than replacing it.
5. WHEN a user invokes select-all, THE Canvas SHALL select every Node in the current Design.
6. WHEN a user presses the escape key WHILE a selection exists, THE Canvas SHALL clear the selection.
7. WHEN a user clicks on empty Canvas space, THE Canvas SHALL clear the current selection.
8. WHILE two or more Nodes are selected, THE Canvas SHALL display a bounding box enclosing the selection.

### Requirement 4: Drag-and-Drop Resource Palette

**User Story:** As an architect, I want a searchable, categorized palette of AWS resources, so that I can quickly find and place the resources I need.

#### Acceptance Criteria

1. THE Palette SHALL list available resource types grouped by service category, using the schemas returned by the resource schema endpoint.
2. WHEN a user types text into the Palette search field, THE Palette SHALL filter listed resource types to those whose display name, resource type, or category contains the search text, case-insensitively.
3. WHEN a user begins dragging a Palette item onto the Canvas, THE Studio SHALL display a drag preview and set the drop effect to copy.
4. WHEN a user drops a Palette item onto the Canvas, THE Studio SHALL create a new Node of the corresponding resource type at the drop position with a unique Terraform resource name.
5. WHEN a Node is created from the Palette, THE Studio SHALL initialize the Node's configuration with the schema-defined default values for its properties.
6. WHEN a user selects a Palette item and presses the placement key, THE Studio SHALL create a Node of that resource type at the current Viewport center without requiring a pointer drag.
7. WHEN a user marks a resource type as a favorite, THE Palette SHALL display that resource type in a Favorites group until the user removes it.
8. WHEN a user places a Node of a resource type, THE Palette SHALL record that resource type in a Recents group ordered by most recent use, retaining at most 12 entries.
9. THE Palette SHALL be fully operable by keyboard, allowing focus traversal of groups and items and activation of placement without a pointer.

### Requirement 5: Typed Nodes, Handles, and Connections

**User Story:** As an architect, I want typed resource nodes with connection handles, so that I can express relationships and dependencies between resources.

#### Acceptance Criteria

1. THE Studio SHALL render each Node with a visual style, icon, and label determined by its resource type and Resource Schema.
2. THE Studio SHALL render connection Handles on each Node at positions defined by its Resource Schema.
3. WHEN a user drags from a source Handle to a target Handle, THE Studio SHALL create an Edge between the two Nodes IF the connection is permitted by the source resource type's allowed edge targets.
4. IF a user attempts to create an Edge whose target resource type is not in the source resource type's allowed edge targets, THEN THE Studio SHALL reject the connection and display a message identifying the disallowed relationship.
5. IF a user attempts to create an Edge that would duplicate an existing Edge of the same type between the same source and target, THEN THE Studio SHALL reject the connection and retain the existing Edge.
6. IF a user attempts to create an Edge from a Node to itself, THEN THE Studio SHALL reject the connection.
7. WHEN an Edge is created, THE Studio SHALL assign it an edge type derived from the relationship between the connected resource types.
8. WHEN a user selects an Edge and invokes delete, THE Studio SHALL remove the Edge and preserve both connected Nodes.
9. WHEN a Node is deleted, THE Studio SHALL delete all Edges connected to that Node.

### Requirement 6: Containers, Grouping, and Nesting

**User Story:** As an architect, I want container resources like VPCs to hold child resources, so that my diagrams reflect real network topology.

#### Acceptance Criteria

1. WHERE a resource type is defined as a container by its Resource Schema, THE Studio SHALL render its Node as a resizable container region.
2. WHEN a user drops or drags a Node inside the bounds of a container Node, THE Studio SHALL set the container as the dropped Node's parent.
3. WHEN a container Node is moved, THE Studio SHALL move all of its child Nodes by the same delta so that children remain positioned relative to the container.
4. WHEN a user drags a child Node outside the bounds of its container, THE Studio SHALL remove the parent relationship for that Node.
5. IF a user attempts to place a container inside a child of that same container, THEN THE Studio SHALL reject the nesting to prevent a cycle.
6. WHEN a container Node is deleted AND the user confirms cascade deletion, THE Studio SHALL delete the container and all of its descendant Nodes and their Edges.
7. WHEN a container Node is deleted AND the user declines cascade deletion, THE Studio SHALL delete only the container and reassign its children to the container's parent, or to no parent IF the container had no parent.
8. WHEN a child Node's parent container is established, THE Studio SHALL make the parent relationship available to Terraform generation so that child resources reference the container resource where the provider schema requires it.

### Requirement 7: Canvas-to-Terraform Generation

**User Story:** As an engineer, I want the canvas to generate production-quality Terraform, so that I can provision the infrastructure I designed.

#### Acceptance Criteria

1. WHEN a user requests generation, THE Studio SHALL produce Terraform HCL representing every Node as a resource block with its configured arguments.
2. WHEN generation produces HCL, THE Studio SHALL organize output into separate files for resources, variables, outputs, provider configuration, and Terraform settings.
3. WHEN two Nodes are connected by an Edge that represents a reference, THE Studio SHALL emit a Terraform interpolation from the referencing resource to the referenced resource's attribute rather than a literal value.
4. WHERE a resource depends on another resource without a direct attribute reference, THE Studio SHALL emit a `depends_on` entry expressing the dependency.
5. WHERE a property is marked sensitive by its Resource Schema, THE Studio SHALL extract the property into an input variable marked sensitive rather than emitting a literal value.
6. WHEN generation completes, THE Studio SHALL format the output to be equivalent to the result of `terraform fmt`.
7. WHEN a user edits a Node property, an Edge, or a Node position affecting generation, THE Studio SHALL update the live code preview within 500 milliseconds of the last change, using debounced regeneration.
8. THE Studio SHALL provide a per-resource code view that displays the HCL for a single selected Node.
9. WHEN a user requests a module packaging option, THE Studio SHALL emit the design as a reusable Terraform module with declared input variables and output values.
10. WHERE a remote backend configuration is provided, THE Studio SHALL emit a backend block in the Terraform settings file matching the provided configuration.
11. IF a Node has unresolved required properties at generation time, THEN THE Studio SHALL still produce output for valid Nodes AND include a warning identifying each Node with unresolved required properties.

### Requirement 8: Terraform-to-Canvas Import and Round-Trip

**User Story:** As an engineer, I want to import existing Terraform into the canvas, so that I can visualize and evolve infrastructure I already have.

#### Acceptance Criteria

1. WHEN a user imports valid Terraform HCL, THE Studio SHALL parse the configuration and create one Node per resource block with its arguments mapped to Node configuration.
2. WHEN imported Terraform contains an interpolation from one resource to another, THE Studio SHALL create an Edge representing that reference between the corresponding Nodes.
3. WHEN imported Terraform contains a `depends_on` relationship, THE Studio SHALL create an Edge representing that dependency.
4. IF imported Terraform references a resource type without a matching Resource Schema, THEN THE Studio SHALL create a generic Node that preserves the raw configuration and mark the Node as unrecognized.
5. IF imported Terraform is syntactically invalid, THEN THE Studio SHALL abort the import and display an error message identifying the location of the parse failure.
6. FOR ALL Designs composed solely of recognized resource types, generating HCL from the Design and then importing that HCL SHALL produce a Design whose Nodes, configurations, and Edges are equivalent to the original (round-trip property).
7. WHEN a user imports Terraform into an existing non-empty Design, THE Studio SHALL prompt the user to choose between replacing the current Design and merging the imported resources.
8. THE Studio SHALL provide a pretty-printer that formats any Design's Terraform representation into canonical HCL suitable for re-import.

### Requirement 9: Terraform Correctness, Validation, and Analysis

**User Story:** As an engineer, I want validation, cost, and policy feedback on the canvas, so that I can catch problems before applying.

#### Acceptance Criteria

1. WHEN a user requests validation, THE Studio SHALL evaluate each Node against its Resource Schema and report an error for each required property that is unset or each property value that fails its validation rule.
2. WHEN a user requests validation, THE Studio SHALL run `terraform validate` against the generated configuration and surface any reported errors on the canvas associated with the relevant Nodes.
3. WHEN validation completes, THE Studio SHALL visually mark each Node that has one or more errors as invalid and each Node with only warnings as warned.
4. WHEN a user requests a cost estimate, THE Studio SHALL invoke the platform cost estimation service and display an estimated monthly cost annotation on each Node for which the service returns an estimate.
5. WHEN a user requests a policy check, THE Studio SHALL invoke the platform policy evaluation service and display, for each policy failure, the affected Node and the failed policy identifier.
6. IF the generated configuration cannot be validated because the validation service is unavailable, THEN THE Studio SHALL display a message that validation could not be completed and SHALL retain the last known validation state.
7. WHEN a user selects a Node that has validation errors, THE Studio SHALL display the full list of that Node's errors in the properties area.

### Requirement 10: Resource Schema System and Property Forms

**User Story:** As a user, I want typed, validated property forms for each resource, so that I can configure resources correctly without hand-writing HCL.

#### Acceptance Criteria

1. THE Studio SHALL render a property form for the selected Node with one input control per property defined in the Node's Resource Schema.
2. THE Studio SHALL render each property control according to its schema type, including text, number, boolean, single-select, multi-select, key-value map, list, CIDR, and JSON controls.
3. WHERE a property defines an enumerated set of allowed values, THE property control SHALL restrict input to those values.
4. WHERE a property defines a default value, THE property control SHALL display the default value until the user provides a different value.
5. WHEN a user enters a value that violates a property's validation rule, THE Studio SHALL display an inline validation message and mark the field invalid.
6. THE Studio SHALL visually distinguish required properties from optional properties.
7. WHERE a property is marked sensitive, THE property control SHALL mask the entered value in the display.
8. WHERE a Resource Schema defines dynamic or repeatable blocks, THE Studio SHALL allow the user to add and remove instances of those blocks.
9. WHERE a property is a reference to another resource, THE property control SHALL offer a selection of Nodes on the Canvas whose resource type matches the referenced type.
10. WHEN the platform ingests an updated provider schema, THE Resource Schema System SHALL make the updated property definitions available to new property forms without requiring a client rebuild.

### Requirement 11: Design System and Reusable Component Libraries

**User Story:** As a platform team lead, I want reusable components and shared libraries, so that teams can standardize on approved building blocks.

#### Acceptance Criteria

1. WHEN a user selects one or more Nodes and invokes create-component, THE Studio SHALL create a Component definition capturing those Nodes, their Edges, and their configurations.
2. WHEN a user places a Component from the Component list, THE Studio SHALL create an Instance of that Component on the Canvas.
3. WHEN a Component definition is edited, THE Studio SHALL propagate the change to every Instance of that Component that does not have a conflicting Override for the changed property.
4. WHEN a user changes a property on an Instance, THE Studio SHALL record the change as an Override local to that Instance and SHALL not alter the Component definition.
5. WHEN a user invokes reset-overrides on an Instance, THE Studio SHALL remove the Instance's Overrides and restore the values from the Component definition.
6. WHERE a Component defines Variants, THE Studio SHALL allow an Instance to switch among the defined Variants.
7. WHEN a user publishes a Component to a Library, THE Studio SHALL create a versioned Library entry accessible to the scope selected by the user (team or organization).
8. WHEN a Library publishes a new version of a Component, THE Studio SHALL notify Designs that consume the Component and allow each consuming Design to update to the new version or remain on the current version.
9. THE Studio SHALL provide a Blueprint gallery of full-design templates, and WHEN a user selects a Blueprint, THE Studio SHALL create a new Design populated with the Blueprint's Nodes and Edges.
10. FOR ALL Instances, applying a Component update and then resetting Overrides SHALL yield configuration equivalent to a freshly placed Instance of the same Component version (idempotence of reset).

### Requirement 12: Real-Time Multiplayer Collaboration

**User Story:** As a team member, I want to co-edit a design with teammates in real time, so that we can collaborate without version conflicts.

#### Acceptance Criteria

1. WHEN two or more users open the same Design, THE Studio SHALL establish a shared editing session over a realtime channel and reflect each user's Node and Edge changes to all other participants within 300 milliseconds under nominal network conditions.
2. WHILE a collaboration session is active, THE Studio SHALL display a distinct labeled cursor for each remote participant at that participant's pointer position on the Canvas.
3. WHILE a collaboration session is active, THE Studio SHALL display each remote participant's current selection using a color associated with that participant.
4. WHEN two participants concurrently edit different properties of the same Node, THE Studio SHALL apply both changes using a conflict-free merge so that no change is lost.
5. WHEN two participants concurrently edit the same property of the same Node, THE Studio SHALL converge all participants to a single deterministic resulting value.
6. WHEN a user activates Follow Mode targeting another participant, THE Studio SHALL continuously match the follower's Viewport to the followed participant's Viewport until Follow Mode is deactivated.
7. WHEN a user locks a Node, THE Studio SHALL prevent all other participants from modifying that Node's position or configuration until the lock is released, AND SHALL indicate the lock and its owner to all participants.
8. IF a participant's realtime connection is lost, THEN THE Studio SHALL allow the participant to continue editing locally AND SHALL reconcile the local changes with the shared session upon reconnection without losing accepted changes.
9. WHEN a participant leaves the session, THE Studio SHALL remove that participant's cursor, selection, and Presence indicators for all remaining participants within 5 seconds.
10. THE Studio SHALL restrict each collaboration session to participants who belong to the Design's Organization and hold at least commenter access to the Design.

### Requirement 13: Comments, Mentions, and Review Flow

**User Story:** As a reviewer, I want to leave comments and run an approval flow, so that designs can be reviewed before being exported.

#### Acceptance Criteria

1. WHEN a user pins a comment to a Node or a Canvas region, THE Studio SHALL create a comment thread anchored to that Node or region and display a comment marker at the anchor.
2. WHEN a user replies to a comment thread, THE Studio SHALL append the reply to the thread in chronological order.
3. WHEN a user mentions another user in a comment using the mention syntax, THE Studio SHALL notify the mentioned user through the platform notification mechanism.
4. WHEN a user resolves a comment thread, THE Studio SHALL mark the thread resolved and hide its marker from the default Canvas view while retaining the thread for later reference.
5. WHEN a user reopens a resolved comment thread, THE Studio SHALL mark the thread unresolved and restore its marker.
6. WHEN a user submits a Design for review, THE Studio SHALL set the Design's review state to in-review and record the requested reviewers.
7. WHEN all requested reviewers approve a Design in review, THE Studio SHALL set the Design's review state to approved.
8. IF a reviewer requests changes on a Design in review, THEN THE Studio SHALL set the Design's review state to changes-requested and record the requesting reviewer.
9. THE Studio SHALL restrict comment creation to users with at least commenter access to the Design.

### Requirement 14: Version History, Autosave, and Restore

**User Story:** As a user, I want automatic and named versions with restore, so that I never lose work and can revert mistakes.

#### Acceptance Criteria

1. WHILE a Design has unsaved changes, THE Studio SHALL autosave the Design no more than once every 5 seconds and only when changes exist since the last save.
2. WHEN a user manually saves a Design, THE Studio SHALL persist the current Nodes, Edges, and Canvas state and record a Version.
3. WHEN a user creates a named Version, THE Studio SHALL store a snapshot of the Design labeled with the provided name and the creating user.
4. WHEN a user opens the version history, THE Studio SHALL list Versions in reverse chronological order with their labels, authors, and timestamps.
5. WHEN a user restores a Version, THE Studio SHALL replace the current Design state with the selected Version's snapshot AND record a new Version representing the restore.
6. FOR ALL Versions, restoring a Version and then generating HCL SHALL produce output equivalent to generating HCL from that Version's snapshot at the time it was captured (fidelity of snapshots).
7. IF an autosave fails due to a transient backend error, THEN THE Studio SHALL retain the unsaved changes locally, display a non-blocking save-failure indicator, and retry on the next autosave interval.

### Requirement 15: Branching and Visual Diff

**User Story:** As an engineer, I want to branch a design and merge changes, so that I can explore alternatives and reconcile parallel work.

#### Acceptance Criteria

1. WHEN a user creates a Branch from a Design, THE Studio SHALL create an independent editable line of the Design initialized from the source state.
2. WHEN a user edits a Branch, THE Studio SHALL not alter the source Design or any other Branch.
3. WHEN a user requests a visual diff between two Versions or Branches, THE Studio SHALL display added Nodes, removed Nodes, and Nodes with changed configuration using distinct visual indicators.
4. WHEN a user merges a Branch into a target, THE Studio SHALL combine the changes AND, IF a Node was modified differently on both sides, present the conflicting Node for the user to resolve before completing the merge.
5. IF a merge is attempted while unresolved conflicts remain, THEN THE Studio SHALL block completion of the merge until every conflict is resolved.
6. WHEN a merge completes, THE Studio SHALL record a Version on the target capturing the merged result.

### Requirement 16: Assets and Plugin Ecosystem

**User Story:** As an ecosystem developer, I want to extend the studio with plugins and custom assets, so that the studio can support new resource types and workflows.

#### Acceptance Criteria

1. THE Studio SHALL provide icon sets that can be assigned to Nodes, and WHEN a user assigns an icon to a Node, THE Studio SHALL render the assigned icon on that Node.
2. THE Studio SHALL expose a plugin API through which a Plugin can register custom Node types, panels, and commands.
3. WHEN a Plugin registers a custom Node type, THE Studio SHALL make that Node type available in the Palette under a category designated by the Plugin.
4. THE Studio SHALL execute each Plugin in a sandbox that denies the Plugin direct access to network endpoints, browser storage, and the DOM outside the Plugin's designated container.
5. IF a Plugin attempts an operation outside its granted permissions, THEN THE Studio SHALL deny the operation and record the denied attempt in the audit log.
6. IF a Plugin throws an unhandled error or exceeds its execution time budget, THEN THE Studio SHALL terminate the Plugin's current operation and keep the rest of the Studio responsive.
7. WHEN an administrator installs a Plugin from the marketplace for an Organization, THE Studio SHALL make the Plugin available only to that Organization's users.
8. WHEN a user uninstalls a Plugin, THE Studio SHALL remove the Plugin's registered Node types, panels, and commands from the user's Studio session.

### Requirement 17: Import and Export Interoperability

**User Story:** As an engineer, I want to move designs in and out of the studio in multiple formats, so that the studio fits my existing tooling.

#### Acceptance Criteria

1. WHEN a user exports a Design to a linked Workspace, THE Studio SHALL write the generated Terraform files into the Workspace at the path specified by the user.
2. WHEN a user exports a Design to a connected version control repository, THE Studio SHALL commit the generated Terraform files to the specified branch with the provided commit message.
3. WHEN a user exports a Design as an archive, THE Studio SHALL produce a downloadable archive containing all generated Terraform files.
4. WHEN a user imports architecture from a live AWS account using the platform account scanner, THE Studio SHALL create Nodes and Edges representing the discovered resources and their relationships.
5. WHEN a user imports from Terraform state, THE Studio SHALL create Nodes representing the resources present in the state.
6. WHEN a user exports the Canvas as an image, THE Studio SHALL produce a PNG, SVG, or PDF, as selected by the user, that depicts the current Design.
7. IF an export target already contains files that would be overwritten AND the user has not selected the overwrite option, THEN THE Studio SHALL abort the export and report the conflicting files.
8. WHERE an export runs against a version control repository, THE Studio SHALL perform the export asynchronously and report the completion status to the user when the operation finishes.

### Requirement 18: Layout, Auto-Arrange, and Diagram Styling

**User Story:** As an architect, I want automatic layout and architecture-diagram styling, so that my diagrams are readable without manual arrangement.

#### Acceptance Criteria

1. WHEN a user invokes auto-layout, THE Studio SHALL reposition Nodes using a layout algorithm that minimizes Edge crossings while preserving container parent-child containment.
2. WHEN auto-layout runs on a Design containing containers, THE Studio SHALL arrange each container's children within the bounds of that container.
3. WHEN a user selects a layout direction (top-to-bottom, left-to-right, or radial), THE Studio SHALL apply auto-layout in the selected direction.
4. WHEN a user creates a Region to represent an availability zone or logical grouping, THE Studio SHALL render the Region as a labeled boundary and treat Nodes within it as members of that Region.
5. WHEN auto-layout completes, THE Studio SHALL record the change as a single undoable operation.
6. THE Studio SHALL preserve the resource configuration and Edges of all Nodes when auto-layout changes only their positions (invariant: layout does not alter configuration or connectivity).

### Requirement 19: Theming, Shortcuts, and Command Palette

**User Story:** As a power user, I want theming, keyboard shortcuts, and a command palette, so that I can work efficiently and comfortably.

#### Acceptance Criteria

1. THE Studio SHALL provide a light theme and a dark theme, and WHEN a user selects a theme, THE Studio SHALL apply the selected theme to all Studio surfaces.
2. WHERE the user has not chosen a theme, THE Studio SHALL apply the theme indicated by the operating system preference.
3. THE Studio SHALL style all surfaces using Design Tokens so that theme changes apply consistently across components.
4. WHEN a user opens the Command Palette, THE Studio SHALL present a searchable list of available commands with their keyboard shortcuts.
5. WHEN a user selects a command from the Command Palette, THE Studio SHALL execute that command in the current Design context.
6. THE Studio SHALL provide keyboard shortcuts for at least save, undo, redo, delete, select-all, fit-to-view, zoom-in, zoom-out, and open-command-palette.
7. WHEN a user opens a context menu on a Node, an Edge, or the Canvas, THE Studio SHALL present the actions applicable to the target of the menu.

### Requirement 20: Undo, Redo, and History

**User Story:** As a user, I want reliable undo and redo, so that I can experiment freely and recover from mistakes.

#### Acceptance Criteria

1. WHEN a user performs an editing operation that changes Nodes, Edges, or configuration, THE Studio SHALL record the operation on the undo history.
2. WHEN a user invokes undo, THE Studio SHALL revert the most recent recorded operation and move it to the redo history.
3. WHEN a user invokes redo, THE Studio SHALL reapply the most recently undone operation and move it back to the undo history.
4. WHEN a user performs a new editing operation after one or more undos, THE Studio SHALL clear the redo history.
5. FOR ALL editing operations, performing the operation and then invoking undo SHALL restore the Design to a state equivalent to the state before the operation (round-trip property).
6. THE Studio SHALL retain at least the 50 most recent editing operations in the undo history.
7. WHILE a collaboration session is active, THE Studio SHALL scope each participant's undo to that participant's own operations so that undo does not revert another participant's changes.

### Requirement 21: Multi-Tenancy, Permissions, and Sharing

**User Story:** As an organization administrator, I want strict tenant isolation and role-based sharing, so that designs remain private and access is controlled.

#### Acceptance Criteria

1. THE Studio SHALL scope every Design, Component, Library, Version, Branch, comment, and Presence record to the Organization that owns it, enforced by Row-Level Security in the database.
2. IF a user requests a Design that belongs to a different Organization, THEN THE Studio SHALL respond as though the Design does not exist and SHALL not disclose its existence.
3. THE Studio SHALL support the roles viewer, commenter, editor, and admin for each Design.
4. WHERE a user holds the viewer role on a Design, THE Studio SHALL allow the user to view and export the Design but SHALL reject edits and comments.
5. WHERE a user holds the commenter role on a Design, THE Studio SHALL allow viewing, exporting, and commenting but SHALL reject edits to Nodes and Edges.
6. WHERE a user holds the editor role on a Design, THE Studio SHALL allow viewing, commenting, and editing but SHALL reject changes to sharing settings and role assignments.
7. WHERE a user holds the admin role on a Design, THE Studio SHALL allow all operations including sharing settings and role assignments.
8. WHEN an authorized user creates a Share Link with a specified role, THE Studio SHALL generate a link that grants that role to recipients who open it.
9. WHERE a Share Link is configured as public read-only, THE Studio SHALL allow unauthenticated recipients to view the Design without granting edit or comment access.
10. WHEN an authorized user revokes a Share Link, THE Studio SHALL immediately deny access to any recipient using that link.
11. WHERE a Share Link has an expiration time, THE Studio SHALL deny access through that link after the expiration time.

### Requirement 22: Performance and Scale

**User Story:** As an architect working on large systems, I want the canvas to stay responsive with thousands of nodes, so that I can design at scale.

#### Acceptance Criteria

1. WHILE a Design contains up to 5000 Nodes, THE Canvas SHALL maintain a rendering frame rate of at least 30 frames per second during pan and zoom on the reference hardware profile.
2. WHILE a Design contains more Nodes than fit in the Viewport, THE Canvas SHALL render only the Nodes intersecting or near the Viewport, deferring rendering of off-screen Nodes.
3. WHEN a Design with up to 5000 Nodes is opened, THE Studio SHALL present an interactive Canvas within 3 seconds on the reference hardware profile.
4. WHEN a user edits a single Node's property, THE Studio SHALL re-render only the affected Node and its connected Edges rather than the entire Canvas.
5. THE Studio SHALL debounce autosave and code generation so that continuous editing does not trigger more than one persistence operation per 5 seconds and one generation per 500 milliseconds.
6. IF a Design exceeds the Plan Quota for maximum Nodes, THEN THE Studio SHALL prevent creation of additional Nodes and inform the user of the limit.

### Requirement 23: Persistence and Data Model

**User Story:** As a platform engineer, I want a durable, org-isolated data model, so that all studio artifacts are stored consistently.

#### Acceptance Criteria

1. THE Studio SHALL persist each Design with its Nodes, Edges, Canvas state, owning Organization, optional Workspace association, and creating user.
2. THE Studio SHALL persist Components, Libraries, Versions, Branches, comments, collaborators, and Presence subscriptions with references to their owning Design or Organization.
3. WHEN a Node is persisted, THE Studio SHALL store its resource type, label, Terraform resource name, position, size, parent container reference, and configuration.
4. THE Studio SHALL enforce that each Node's Terraform resource name is unique within its Design.
5. WHEN an Edge is persisted, THE Studio SHALL store its source Node, target Node, edge type, and any edge configuration.
6. WHEN a Design is deleted, THE Studio SHALL remove or archive its Nodes, Edges, Versions, Branches, and comments in a single atomic operation so that no orphaned records remain.
7. THE Studio SHALL remain backward compatible with Designs created by the existing designer by reading the existing `canvasJson`, `DesignNode`, and `DesignEdge` structures.

### Requirement 24: Realtime Infrastructure and Presence

**User Story:** As a platform engineer, I want a reliable realtime channel and presence store, so that collaboration is consistent and observable.

#### Acceptance Criteria

1. THE Studio SHALL provide a realtime channel per Design over which editing operations and Presence updates are exchanged.
2. WHEN a user joins a Design's realtime channel, THE Studio SHALL record the user's Presence in a shared Presence store keyed by Design.
3. WHEN a user leaves or disconnects from a Design's realtime channel, THE Studio SHALL remove the user's Presence from the shared Presence store within 5 seconds.
4. THE Studio SHALL deliver editing operations on the realtime channel in an order that all participants converge to the same Design state.
5. IF the realtime channel is temporarily unavailable, THEN THE Studio SHALL queue outbound operations locally and transmit them when the channel is restored.
6. THE Studio SHALL restrict subscription to a Design's realtime channel to authenticated users who hold at least commenter access to that Design.

### Requirement 25: Commercial Readiness, Quotas, and Observability

**User Story:** As a product owner, I want quotas, audit logging, and observability, so that the studio can be operated as a commercial multi-tenant service.

#### Acceptance Criteria

1. THE Studio SHALL enforce Plan Quotas for the number of Designs, active collaborators per Design, installed Plugins, and published Library versions per Organization.
2. IF an action would exceed a Plan Quota, THEN THE Studio SHALL reject the action and inform the user which limit was reached and how to increase it.
3. WHEN a user performs a create, update, delete, share, export, or plugin-management action, THE Studio SHALL record an audit log entry containing the actor, action, target, Organization, and timestamp.
4. THE Studio SHALL emit telemetry for Design open, save, generation, export, and collaboration session events without recording resource configuration secret values.
5. WHILE a Design is loading, THE Studio SHALL display a loading state, AND WHERE a Design contains no Nodes, THE Studio SHALL display an empty state that guides the user to add a resource.
6. IF a backend operation fails, THEN THE Studio SHALL display a user-facing error message that describes the failure without exposing internal stack traces.
7. THE Studio SHALL externalize all user-facing text through a localization mechanism so that the interface can be translated without code changes.

### Requirement 26: Accessibility

**User Story:** As a user relying on assistive technology, I want the studio to be operable by keyboard and screen reader, so that I can design infrastructure without a pointer.

#### Acceptance Criteria

1. THE Studio SHALL provide keyboard operation for placing Nodes, selecting Nodes and Edges, moving Nodes, creating Edges, and opening the properties form.
2. THE Studio SHALL assign an accessible name to each Node that conveys the resource label and resource type to assistive technology.
3. WHEN a user navigates the interface by keyboard, THE Studio SHALL display a visible focus indicator on the focused element.
4. THE Studio SHALL meet a minimum contrast ratio of 4.5 to 1 for normal-size text and interface labels in both light and dark themes.
5. WHEN a validation error is displayed for a property field, THE Studio SHALL associate the error message with the field so that assistive technology announces it.
6. THE Studio SHALL ensure that all interactive controls are reachable and operable in a logical focus order using only the keyboard.

### Requirement 27: Security and Safe Generation

**User Story:** As a security engineer, I want safe generation, credential handling, and sandboxing, so that the studio does not introduce vulnerabilities.

#### Acceptance Criteria

1. WHEN the Studio generates HCL from user-provided values, THE Studio SHALL encode those values so that they cannot alter the structure of the generated configuration (injection prevention).
2. WHERE a property holds a provider credential or secret, THE Studio SHALL not persist the secret value in the Design and SHALL not include the secret value in exported files, references to a secret manager or variable instead.
3. WHEN a Share Link is generated, THE Studio SHALL use a link token that is unguessable and SHALL grant only the role configured for that link.
4. IF a request presents an invalid, revoked, or expired Share Link token, THEN THE Studio SHALL deny access.
5. THE Studio SHALL treat imported Terraform, imported account scan data, and Plugin-provided content as untrusted input and SHALL validate it before use.
6. WHEN a Plugin requests a capability, THE Studio SHALL grant only capabilities explicitly permitted for that Plugin and SHALL deny all others.
7. THE Studio SHALL transmit realtime collaboration traffic and API traffic over encrypted connections.
