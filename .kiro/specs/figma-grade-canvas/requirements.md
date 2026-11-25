# Requirements Document

## Introduction

**Figma-Grade Canvas** elevates the drag-and-drop infrastructure maker into a full design tool with **exact Figma feature parity**. Where the existing Visual Infra Studio delivers a "Figma for infrastructure" experience (infinite canvas, multiplayer, component libraries, versioning), it treats every object on the canvas as a typed infrastructure resource. This feature adds the complete **design-editor object model and tool set** that makes Figma what it is: freeform vector and shape drawing, rich text, fills/strokes/effects, frames with constraints and Auto Layout, reusable styles and design variables, design-grade components with component properties and variants, prototyping and present mode, pages, masks, image handling, precise transforms, layers panel, export presets and slices, guides and measurement, and the tool/shortcut system that ties them together.

The result is a single canvas on which a user can both **design** (like Figma) and **generate infrastructure** (like the Studio): infrastructure resource nodes become one kind of layer among shapes, text, frames, and vectors, and Terraform generation continues to operate over the resource-node subset while ignoring purely visual layers.

### Relationship to the Existing Studio

Figma-Grade Canvas is a **superset** of, and integrates with, the `visual-infra-studio` feature. It **reuses rather than re-specifies** the following already-defined capabilities, and MUST remain compatible with them:

- **Canvas foundation & navigation** (`visual-infra-studio` Req 1): infinite/zoom/pan canvas, minimap, rulers, background — reused as the host surface.
- **Selection, snapping, alignment, distribution, z-order** (`visual-infra-studio` Req 2, 3): extended to operate over all layer kinds.
- **Real-time multiplayer collaboration** (`visual-infra-studio` Req 12, 24): the Yjs CRDT document, `CollabBridge` WebSocket, presence/cursors/follow/locks — the design object model is stored in the same CRDT and this feature adds cursor chat, reactions, and spotlight.
- **Comments and review** (`visual-infra-studio` Req 13): reused, and extended to prototype/present mode.
- **Version history, autosave, branching, diff/merge** (`visual-infra-studio` Req 14, 15): reused for the richer document.
- **Permissions, sharing, multi-tenancy (RLS), quotas, audit, telemetry** (`visual-infra-studio` Req 21, 23, 25): all new artifacts (pages, styles, variables, prototypes, export presets) are org-scoped by Row-Level Security and gated by the existing role lattice.
- **Command palette, theming, shortcuts, undo/redo, accessibility, security** (`visual-infra-studio` Req 19, 20, 26, 27): extended with the new tools' commands and shortcuts.
- **Terraform generation and import** (`visual-infra-studio` Req 7, 8): unchanged in behavior; generation reads only resource-node layers.

Where this document references those requirements, the intent is integration and non-regression, not duplication.

### Platform Foundation

The feature builds on the existing stack: a .NET backend (Clean Architecture: `Domain`, `Application`, `Infrastructure`, `Api`, `Workers`; EF Core + PostgreSQL with **Row-Level Security** for org isolation; Redis for presence and pub/sub; a **transactional outbox**), a React + TypeScript frontend (Vite, CSS Modules, Radix primitives, `ThemeProvider`), the `@xyflow/react` canvas, a **Yjs** CRDT collaboration document relayed over the `CollabBridge` WebSocket, and a Tauri desktop shell. The existing `InfraDesign`/`DesignNode`/`DesignEdge` model and `/api/v1/studio/*` and `/api/v1/designer/*` APIs are preserved.

### Non-Binding Library Notes

Candidate libraries are **non-binding** implementation notes for the design phase to finalize: a scene renderer for high-object-count vector/raster drawing (custom Canvas2D/WebGL, PixiJS, or Konva) layered with or alongside `@xyflow/react`; Bézier/vector math (custom or `paper.js`/`bezier-js`); rich-text model (custom rope/`prosemirror`-style); color/gradient math (`culori`); font handling (`fontkit`/`opentype.js`); measurement/booleans (`polygon-clipping`, `martinez`); `Yjs` (reuse) for CRDT; `fast-check` (frontend) and `FsCheck` (backend) for property tests. These are candidates only; requirements capture testable behavior, not implementation mandates.

---

## Glossary

- **Canvas**: The infinite, zoomable, pannable surface hosted by Visual Infra Studio.
- **Layer**: Any object placed on the Canvas. The unified base type for all object kinds below. Layers form an ordered tree.
- **Layer Kind**: The concrete type of a Layer: `frame`, `group`, `rectangle`, `ellipse`, `line`, `polygon`, `star`, `vector`, `text`, `image`, `resource` (an infrastructure resource node), `connector`, `section`, or `sticky`.
- **Resource Node**: A Layer of kind `resource` — the existing typed infrastructure node from the Studio, now a member of the layer model.
- **Frame**: A container Layer with its own coordinate system, optional clipping, constraints for children, optional layout grids, and optional Auto Layout.
- **Group**: A lightweight container Layer that bounds its children without its own clipping or layout.
- **Vector**: A Layer defined by a **vector network** of anchor points and Bézier segments.
- **Anchor Point**: A point in a vector network, with optional incoming/outgoing Bézier control handles.
- **Paint**: A fill or stroke definition: solid color, gradient (linear/radial/angular/diamond), or image.
- **Gradient Stop**: A color at a normalized position within a gradient.
- **Effect**: A visual effect applied to a Layer: drop shadow, inner shadow, layer blur, or background blur.
- **Blend Mode**: The compositing mode used to blend a Layer with the content beneath it.
- **Constraint**: A rule binding a child Layer's position/size to its parent Frame's edges when the Frame resizes (left, right, top, bottom, center, scale, stretch).
- **Auto Layout**: A Frame layout that arranges children along an axis with spacing, padding, alignment, wrapping, and per-child sizing (fixed/hug/fill).
- **Layout Grid**: A visual grid overlay on a Frame: uniform grid, columns, or rows, with count/gutter/margin/alignment.
- **Style**: A named, reusable set of properties: color style, text style, effect style, or grid style.
- **Variable**: A named, typed value (color, number, string, or boolean) resolvable per **Mode**, and aliasable to other Variables.
- **Variable Collection**: A named group of Variables sharing a set of Modes.
- **Mode**: A named column of values within a Variable Collection (e.g., "Light"/"Dark").
- **Component**: A reusable design definition (extends the Studio Component) with **Component Properties** and optional **Variants**.
- **Component Property**: A declared, overridable input on a Component: boolean, text, instance-swap, or variant.
- **Variant / Component Set**: A named alternative of a Component; a Component Set groups Variants selectable by variant properties.
- **Instance**: A placed occurrence of a Component, carrying **Overrides** to its properties and nested layers.
- **Interaction**: A prototype behavior on a Layer: a **Trigger** paired with one or more **Actions**.
- **Trigger**: The event that starts an Interaction (on click, on drag, while hovering, while pressing, after delay, on key/mouse, on media event).
- **Action**: The effect of an Interaction (navigate to, back, open/close/swap overlay, scroll to, open link, set variable, conditional).
- **Animation**: The transition used by a navigate/overlay Action (instant, dissolve, move, push, slide, smart animate) with easing/duration.
- **Flow**: A named prototype path beginning at a **Starting Point** Frame.
- **Present Mode**: The runtime preview of a prototype in which Interactions are executed.
- **Page**: A named, independent Canvas within a Design; a Design contains one or more Pages.
- **Design**: The top-level document (the existing `InfraDesign`), now containing Pages, Layers, Styles, Variables, Components, and Prototype data.
- **Export Setting**: A per-Layer configuration producing an output asset (format, scale, suffix).
- **Slice**: A Layer defining an export region independent of object bounds.
- **Guide**: A user-placed horizontal or vertical reference line on a Page.
- **Tool**: An active input mode (move, scale, frame, shape tools, pen, pencil, text, hand, comment, slice).
- **Contextual Toolbar**: The property toolbar whose controls reflect the current selection or active Tool.
- **Overrides**: Property values on an Instance (or nested layer) that differ from its Component definition.

---

## Requirements

### Requirement 1: Unified Layer Object Model and Layers Panel

**User Story:** As a designer, I want every object to be a layer in an ordered, nestable tree with a layers panel, so that I can organize, reorder, rename, lock, and hide any element like I do in Figma.

#### Acceptance Criteria

1. THE Canvas SHALL represent every object as a Layer with a unique id, a Layer Kind, a name, a parent reference, a z-order index among its siblings, and visibility and lock flags.
2. THE Canvas SHALL organize Layers as an ordered tree in which Frames, Groups, and Sections may contain child Layers to arbitrary depth.
3. THE Studio SHALL present a Layers panel that displays the Layer tree with each Layer's name, kind icon, visibility toggle, and lock toggle.
4. WHEN a user renames a Layer in the Layers panel, THE Studio SHALL update that Layer's name and reflect it wherever the name is shown.
5. WHEN a user drags a Layer to a new position or parent in the Layers panel, THE Studio SHALL reorder or reparent the Layer accordingly and update its z-order and coordinate space.
6. WHEN a user toggles a Layer's visibility, THE Canvas SHALL hide or show the Layer and its descendants without deleting them.
7. WHEN a user toggles a Layer's lock, THE Canvas SHALL prevent selection and modification of the locked Layer on the Canvas while still listing it in the Layers panel.
8. WHEN a user selects a Layer in the Layers panel, THE Canvas SHALL select the corresponding Layer, and WHEN a user selects a Layer on the Canvas, THE Layers panel SHALL reveal and highlight it.
9. WHEN a user searches the Layers panel by name, THE Studio SHALL filter the tree to Layers whose name contains the search text, case-insensitively, while preserving ancestor context.
10. WHEN a user groups two or more selected Layers, THE Studio SHALL create a Group containing them at the shallowest common parent, preserving their relative positions and z-order; and WHEN a user ungroups a Group, THE Studio SHALL replace the Group with its children at the Group's position in the tree.
11. THE Studio SHALL treat a Resource Node as a Layer of kind `resource`, so that it participates in the Layer tree, ordering, visibility, locking, grouping, and naming like any other Layer.

### Requirement 2: Shape Drawing Tools

**User Story:** As a designer, I want rectangle, ellipse, line, arrow, polygon, and star tools, so that I can draw primitive shapes directly on the canvas.

#### Acceptance Criteria

1. THE Studio SHALL provide shape tools for rectangle, ellipse, line, arrow, polygon, and star, each activatable by a keyboard shortcut and from the toolbar.
2. WHEN a shape tool is active AND a user presses and drags on the Canvas, THE Studio SHALL create a Layer of the corresponding kind whose bounds match the drag rectangle.
3. WHEN a user holds the constrain-proportions modifier while dragging a shape, THE Studio SHALL constrain the shape to equal width and height (a square, circle, or regular polygon/star).
4. WHEN a user holds the from-center modifier while dragging a shape, THE Studio SHALL grow the shape symmetrically from the drag origin.
5. WHEN a shape tool is active AND a user clicks once without dragging, THE Studio SHALL create a shape of a default size at the click position.
6. WHERE a polygon or star is created, THE Studio SHALL expose an editable point count of at least 3, and for a star an inner-radius ratio between 0 and 1.
7. WHEN a rectangle is created, THE Studio SHALL expose independent corner radii for each of its four corners.
8. WHEN a shape is created, THE Studio SHALL initialize it with a default fill and no stroke, and SHALL make it immediately selectable and editable.

### Requirement 3: Vector Pen Tool, Pencil, and Path Editing

**User Story:** As a designer, I want a pen tool with editable vector networks and boolean operations, so that I can draw and refine arbitrary paths and combine shapes.

#### Acceptance Criteria

1. WHEN the pen tool is active AND a user clicks on the Canvas, THE Studio SHALL add an Anchor Point connected to the previous Anchor Point by a straight segment.
2. WHEN the pen tool is active AND a user presses and drags when placing an Anchor Point, THE Studio SHALL create Bézier control handles producing a curved segment.
3. WHEN a user clicks the first Anchor Point of an open path with the pen tool, THE Studio SHALL close the path.
4. WHEN a user enters vector edit mode on a Vector Layer, THE Studio SHALL allow selecting, moving, adding, and deleting Anchor Points and adjusting their Bézier control handles.
5. WHEN a user changes an Anchor Point's handle mirroring mode (independent, mirrored angle, or mirrored angle and length), THE Studio SHALL constrain the two handles of that point accordingly.
6. WHEN the pencil tool is active AND a user draws a freehand stroke, THE Studio SHALL create a Vector Layer whose path approximates the drawn stroke.
7. WHEN a user invokes a boolean operation (union, subtract, intersect, or exclude) on two or more selected shape or Vector Layers, THE Studio SHALL produce a single Layer whose path is the corresponding boolean combination while preserving the operation's editability.
8. WHEN a user invokes flatten on selected Layers, THE Studio SHALL merge them into a single Vector Layer with one combined path.
9. WHEN a user invokes outline-stroke on a Layer with a stroke, THE Studio SHALL convert the stroke into a filled Vector path.

### Requirement 4: Text Tool and Rich Typography

**User Story:** As a designer, I want a full-featured text tool, so that I can create and format rich text like Figma.

#### Acceptance Criteria

1. WHEN the text tool is active AND a user clicks the Canvas, THE Studio SHALL create an auto-width Text Layer in edit mode; and WHEN a user drags a rectangle, THE Studio SHALL create a fixed-size Text Layer with that bounding box.
2. THE Studio SHALL allow setting a Text Layer's font family, font style/weight, font size, line height, letter spacing, and paragraph spacing.
3. THE Studio SHALL allow horizontal alignment (left, center, right, justified) and vertical alignment (top, middle, bottom) of text within its box.
4. THE Studio SHALL support per-character-range formatting so that different runs within one Text Layer may carry different font, size, weight, color, and decoration.
5. THE Studio SHALL support text decoration (underline, strikethrough), text case transformation (uppercase, lowercase, title, original), and list formatting (unordered, ordered).
6. THE Studio SHALL support resize behaviors auto-width, auto-height, and fixed size, and WHERE auto-width or auto-height is set, THE Studio SHALL resize the box to fit the text content.
7. WHERE a Text Layer's fixed box is smaller than its content AND truncation is enabled, THE Studio SHALL truncate the visible text with an ellipsis.
8. WHERE a font used by a Text Layer is unavailable, THE Studio SHALL substitute a fallback font, preserve the original font selection in the Layer, and indicate the missing font to the user.

### Requirement 5: Fills and Paints

**User Story:** As a designer, I want solid, gradient, and image fills with multiple stacked paints, so that I can style any layer's surface.

#### Acceptance Criteria

1. THE Studio SHALL allow a Layer to have an ordered list of fill Paints, each independently toggleable for visibility, with its own opacity and blend mode.
2. THE Studio SHALL support solid-color fills specified with red, green, blue, and alpha channels.
3. THE Studio SHALL support linear, radial, angular, and diamond gradient fills, each with two or more Gradient Stops at normalized positions with per-stop color and opacity, and an adjustable gradient transform (position, angle, scale).
4. WHEN a user edits a gradient on the Canvas, THE Studio SHALL provide on-canvas handles to move stops and adjust the gradient's direction and extent.
5. THE Studio SHALL support image fills with scale modes fill, fit, crop, and tile, and WHERE tile is selected, an adjustable tile scale.
6. WHEN a user reorders the fill list, THE Studio SHALL composite the fills top-to-bottom in the new order.
7. WHERE a Layer has no visible fills, THE Studio SHALL render the Layer with no fill (transparent surface) while retaining any strokes and effects.
8. THE Studio SHALL support a color picker offering hex, RGB, and HSL input, an eyedropper to sample any on-screen color, and a set of recent and document colors.

### Requirement 6: Strokes

**User Story:** As a designer, I want configurable strokes with alignment, dashes, caps, joins, and arrowheads, so that I can outline and connect shapes precisely.

#### Acceptance Criteria

1. THE Studio SHALL allow a Layer to have an ordered list of stroke Paints, each supporting the same solid/gradient/image Paint types as fills.
2. THE Studio SHALL allow setting stroke weight, and WHERE per-side control is enabled on a rectangle or frame, independent top, right, bottom, and left stroke weights.
3. THE Studio SHALL support stroke alignment inside, center, and outside relative to the Layer's geometry.
4. THE Studio SHALL support dashed strokes with a configurable dash length and gap length, and a dash phase offset.
5. THE Studio SHALL support stroke cap styles (none, round, square, and arrow variants) and join styles (miter, bevel, round).
6. WHERE a Layer is an open path, line, or connector, THE Studio SHALL allow independent start-point and end-point cap/arrowhead decorations.
7. WHEN a user changes any stroke property, THE Canvas SHALL re-render the affected Layer's stroke without altering its fills or effects.

### Requirement 7: Effects — Shadows and Blurs

**User Story:** As a designer, I want drop shadows, inner shadows, and blurs, so that I can add depth and focus to my designs.

#### Acceptance Criteria

1. THE Studio SHALL allow a Layer to have an ordered list of Effects, each independently toggleable for visibility.
2. THE Studio SHALL support drop-shadow and inner-shadow Effects with configurable color, opacity, x/y offset, blur radius, and spread.
3. THE Studio SHALL support a layer-blur Effect that blurs the Layer's own content by a configurable radius.
4. THE Studio SHALL support a background-blur Effect that blurs the content behind a partially transparent Layer by a configurable radius.
5. WHEN a user reorders the Effect list, THE Studio SHALL apply the Effects in the new order.
6. WHEN a user toggles an Effect's visibility off, THE Canvas SHALL render the Layer as though that Effect were absent while retaining its configuration.

### Requirement 8: Appearance — Opacity, Blend Mode, Corner Radius, Rotation, and Flip

**User Story:** As a designer, I want to control opacity, blend mode, corners, rotation, and flipping, so that I have full control over how each layer appears.

#### Acceptance Criteria

1. THE Studio SHALL allow setting a Layer's opacity between 0 and 100 percent, applied to the Layer and its descendants.
2. THE Studio SHALL allow setting a Layer's blend mode from the standard set (normal, darken, multiply, color-burn, lighten, screen, color-dodge, overlay, soft-light, hard-light, difference, exclusion, hue, saturation, color, luminosity).
3. THE Studio SHALL allow setting corner radius on rectangles, frames, and polygon/star points, including independent per-corner radii on rectangles and frames.
4. WHERE corner smoothing is set, THE Studio SHALL render corners with the configured smoothing (squircle) factor.
5. WHEN a user rotates a Layer, THE Studio SHALL rotate it about its center by the specified angle and report the rotation in degrees.
6. WHEN a user flips a Layer horizontally or vertically, THE Studio SHALL mirror the Layer across the corresponding axis without changing its bounding box position.
7. WHERE a Layer is rotated or flipped, THE Studio SHALL preserve the transform through subsequent move, resize, group, and reparent operations.

### Requirement 9: Frames, Constraints, and Layout Grids

**User Story:** As a designer, I want frames with resizing constraints and layout grids, so that my designs adapt predictably and align to a system.

#### Acceptance Criteria

1. WHEN the frame tool is active AND a user drags on the Canvas, THE Studio SHALL create a Frame with its own coordinate system into which Layers can be nested.
2. WHERE a Frame has clip-content enabled, THE Canvas SHALL clip descendant Layers to the Frame's bounds; and WHERE disabled, THE Canvas SHALL render descendants beyond the bounds.
3. THE Studio SHALL allow each child Layer to declare horizontal constraints (left, right, left-and-right, center, scale) and vertical constraints (top, bottom, top-and-bottom, center, scale) relative to its parent Frame.
4. WHEN a Frame is resized, THE Studio SHALL reposition and resize each child according to its constraints.
5. THE Studio SHALL support Layout Grids on a Frame of type uniform-grid, columns, and rows, each with configurable count, gutter, margin, and alignment.
6. WHEN a Layout Grid is enabled, THE Canvas SHALL render the grid overlay within the Frame and scale it with zoom.
7. WHERE snap-to-grid against a Layout Grid is enabled, THE Studio SHALL snap dragged and resized child Layers to the grid's lines and column/row edges.
8. THE Studio SHALL offer preset Frame sizes (common device and screen dimensions) and allow custom Frame dimensions.

### Requirement 10: Auto Layout

**User Story:** As a designer, I want Figma-style Auto Layout, so that frames arrange their children automatically with spacing and resizing rules.

#### Acceptance Criteria

1. WHEN a user enables Auto Layout on a Frame, THE Studio SHALL arrange its direct children in a horizontal or vertical stack in their current order.
2. THE Studio SHALL allow configuring item spacing, and padding for top, right, bottom, and left independently.
3. THE Studio SHALL allow setting primary-axis alignment (start, center, end, space-between) and counter-axis alignment (start, center, end, baseline for text).
4. THE Studio SHALL support per-child sizing on each axis of fixed, hug-contents, and fill-container, and WHEN multiple children are set to fill, THE Studio SHALL divide the available space among them.
5. WHEN a child is added, removed, or reordered within an Auto Layout Frame, THE Studio SHALL re-flow the layout so children remain spaced and aligned per the configuration.
6. WHERE wrapping is enabled on a horizontal Auto Layout Frame, THE Studio SHALL wrap children onto additional rows when they exceed the Frame's width, using the configured row spacing.
7. WHERE a child is marked absolute-position within an Auto Layout Frame, THE Studio SHALL exclude that child from the flow and position it by constraints instead.
8. WHEN Auto Layout is set to hug-contents, THE Studio SHALL resize the Frame to exactly enclose its children plus padding.

### Requirement 11: Transform and Precise Positioning

**User Story:** As a designer, I want precise move, resize, scale, and numeric transforms, so that I can position objects exactly.

#### Acceptance Criteria

1. WHEN a Layer is selected, THE Studio SHALL display transform handles for resizing from edges and corners and a rotation affordance at the corners.
2. WHEN a user drags a resize handle, THE Studio SHALL resize the Layer, and WHILE the constrain-proportions modifier is held, THE Studio SHALL preserve the Layer's aspect ratio.
3. WHEN the scale tool is active AND a user resizes a Layer, THE Studio SHALL scale the Layer's contents including stroke weight, font size, corner radius, and effects proportionally.
4. WHEN a user resizes a Layer without the scale tool, THE Studio SHALL resize its geometry while leaving stroke weight, font size, and corner radius unchanged.
5. THE Studio SHALL provide numeric inputs for a Layer's x, y, width, height, and rotation, and WHEN a user enters a value, THE Studio SHALL apply it exactly.
6. WHERE pixel snapping is enabled, THE Studio SHALL round the position and size of moved and resized Layers to whole logical units.
7. WHEN a user resizes or moves via keyboard, THE Studio SHALL apply a 1-unit change by default and a 10-unit change with the large-step modifier.

### Requirement 12: Alignment, Distribution, Smart Selection, and Tidy Up

**User Story:** As a designer, I want alignment, distribution, smart selection, and tidy-up, so that I can arrange many objects cleanly.

#### Acceptance Criteria

1. WHEN two or more Layers are selected AND a user invokes an alignment command (left, right, top, bottom, center-horizontal, center-vertical), THE Studio SHALL align the selected Layers accordingly relative to the selection bounds, or to the parent Frame when a single Layer is selected within a Frame.
2. WHEN three or more Layers are selected AND a user invokes a distribute command (horizontal or vertical), THE Studio SHALL space them at equal gaps or equal centers along the chosen axis.
3. WHEN a user selects multiple Layers arranged in a row, a column, or a grid, THE Studio SHALL present smart-selection spacing handles that adjust the gap between all selected Layers uniformly.
4. WHEN a user drags a smart-selection reorder handle, THE Studio SHALL reorder the selected Layers and preserve equal spacing.
5. WHEN a user invokes tidy-up on a multi-selection, THE Studio SHALL arrange the Layers into a clean row, column, or grid with equal spacing inferred from their arrangement.
6. WHEN a user sets an explicit spacing value for a smart selection, THE Studio SHALL apply that exact gap between adjacent Layers.

### Requirement 13: Duplicate, Copy/Paste, and Paste Properties

**User Story:** As a designer, I want rich duplicate and copy/paste behaviors, so that I can replicate objects and styles efficiently.

#### Acceptance Criteria

1. WHEN a user duplicates a selection, THE Studio SHALL create copies with new ids offset from the originals and select the copies.
2. WHEN a user duplicates, then moves the duplicate, then duplicates again, THE Studio SHALL repeat the same positional offset for the subsequent duplicate (duplicate-and-repeat).
3. WHEN a user copies a selection and pastes, THE Studio SHALL place the pasted Layers on the current Page, and WHERE a Layer is selected as a paste target, THE Studio SHALL paste into that Layer's coordinate space.
4. WHEN a user invokes paste-here, THE Studio SHALL place the pasted Layers at the current pointer position.
5. WHEN a user copies properties from one Layer and pastes properties onto others, THE Studio SHALL apply the source Layer's fills, strokes, effects, and text properties to the targets without changing their geometry.
6. WHEN a user copies a Layer as PNG or SVG, THE Studio SHALL place a rendered image or SVG of the Layer on the system clipboard.
7. WHEN a user pastes an image or SVG from the system clipboard, THE Studio SHALL create the corresponding Image or Vector Layer on the Canvas.

### Requirement 14: Masking and Image Handling

**User Story:** As a designer, I want masks and image placement with cropping, so that I can compose images and clip content to shapes.

#### Acceptance Criteria

1. WHEN a user selects two or more Layers and invokes use-as-mask, THE Studio SHALL treat the bottom-most selected Layer as a mask that clips the Layers above it within the same group.
2. WHEN a mask is applied, THE Canvas SHALL render masked Layers only within the mask's opaque geometry.
3. WHEN a user removes a mask, THE Studio SHALL restore the previously masked Layers to unmasked rendering.
4. WHEN a user places an image, THE Studio SHALL create an Image Layer containing the image at its natural aspect ratio, scaled to fit a default placement size.
5. WHEN a user enters crop mode on an Image Layer, THE Studio SHALL allow adjusting the visible crop region and the image's position and scale within the Layer bounds.
6. WHEN a user replaces an Image Layer's image, THE Studio SHALL swap the image while preserving the Layer's bounds and fill scale mode.
7. THE Studio SHALL accept common raster formats (PNG, JPG, GIF, WebP) and SVG for placement, and SHALL preserve animation frames for GIF where the renderer supports it.

### Requirement 15: Pages

**User Story:** As a designer, I want multiple pages in one file, so that I can organize related designs together.

#### Acceptance Criteria

1. THE Studio SHALL allow a Design to contain one or more Pages, each with its own independent Canvas of Layers and its own Guides.
2. WHEN a user creates a Page, THE Studio SHALL add a named, empty Page to the Design and make it selectable.
3. WHEN a user renames, reorders, or deletes a Page, THE Studio SHALL update the Design's page list accordingly, and WHERE a delete would remove the only Page, THE Studio SHALL reject the deletion.
4. WHEN a user switches Pages, THE Canvas SHALL display the selected Page's Layers and restore that Page's last viewport.
5. WHEN a user moves or copies selected Layers to another Page, THE Studio SHALL relocate or duplicate them onto the target Page preserving their configuration.
6. THE Studio SHALL scope Styles, Variables, and Components to the Design so that they are shared across all Pages, while Layers, Guides, and viewport are per-Page.
7. WHERE Resource Nodes exist across multiple Pages, THE Studio SHALL include all Pages' Resource Nodes when generating Terraform for the Design, unless the user scopes generation to a single Page.

### Requirement 16: Reusable Styles

**User Story:** As a design-system owner, I want reusable color, text, effect, and grid styles, so that changes propagate consistently.

#### Acceptance Criteria

1. WHEN a user creates a Style from a Layer's fill, stroke, text, effect, or layout-grid configuration, THE Studio SHALL store a named Style capturing those properties.
2. WHEN a user applies a Style to a Layer, THE Studio SHALL bind the corresponding property of the Layer to the Style and render the Style's current values.
3. WHEN a Style's definition is edited, THE Studio SHALL update every Layer bound to that Style to the new values.
4. WHEN a user detaches a Style from a Layer, THE Studio SHALL copy the Style's current values onto the Layer as local values and remove the binding.
5. WHERE a Layer bound to a Style has the corresponding property overridden locally, THE Studio SHALL show the property as detached from the Style.
6. THE Studio SHALL organize Styles into named groups using a path separator in the Style name.
7. WHEN a user publishes Styles to a Library, THE Studio SHALL make them available to other Designs in the permitted scope, reusing the Studio's Library mechanism.

### Requirement 17: Design Variables and Modes

**User Story:** As a design-system owner, I want variables with modes and aliasing, so that I can theme designs and switch contexts like light/dark.

#### Acceptance Criteria

1. THE Studio SHALL allow creating Variable Collections, each containing Variables of type color, number, string, or boolean.
2. THE Studio SHALL allow a Variable Collection to define one or more Modes, and each Variable to hold a distinct value per Mode.
3. WHEN a user binds a Layer property to a Variable, THE Studio SHALL resolve the property to the Variable's value for the active Mode.
4. WHERE a Variable's value is an alias to another Variable, THE Studio SHALL resolve the alias transitively to a concrete value, and SHALL reject an alias that would create a resolution cycle.
5. WHEN a user sets the active Mode on a Frame or Page, THE Studio SHALL resolve all Variable-bound properties within that scope using the selected Mode.
6. WHEN a Variable's value for a Mode is edited, THE Studio SHALL update every property bound to that Variable in that Mode.
7. THE Studio SHALL allow scoping a Variable to specific property categories (for example, color variables to fills and strokes) and SHALL only offer eligible Variables when binding a property.
8. WHERE a color Variable is bound to a Layer used in Terraform generation, THE Studio SHALL treat the resolved value as presentation only and SHALL NOT emit it into generated Terraform.

### Requirement 18: Design Components, Variants, and Component Properties

**User Story:** As a design-system owner, I want components with variants and component properties, so that I can build flexible, configurable building blocks.

#### Acceptance Criteria

1. WHEN a user creates a Component from a selection, THE Studio SHALL define a Component and replace the selection with an Instance of it, extending the Studio's existing component mechanism.
2. WHEN a user combines two or more Components as Variants, THE Studio SHALL create a Component Set with variant properties whose values select among the Variants.
3. THE Studio SHALL allow declaring Component Properties of type boolean, text, instance-swap, and variant on a Component.
4. WHEN a boolean Component Property is bound to a nested Layer's visibility, THE Studio SHALL show or hide that Layer on an Instance according to the Instance's property value.
5. WHEN a text Component Property is bound to a nested Text Layer, THE Studio SHALL set that text on an Instance from the Instance's property value.
6. WHEN an instance-swap Component Property is set on an Instance, THE Studio SHALL replace the designated nested Instance with an Instance of the chosen Component while preserving compatible Overrides.
7. WHEN a user overrides a nested Layer's properties on an Instance, THE Studio SHALL store the Override on the Instance without altering the Component definition.
8. WHEN the Component definition changes, THE Studio SHALL propagate the change to all Instances except where an Instance has a conflicting Override, and WHEN a user resets overrides, THE Studio SHALL restore the Instance to the definition's values.
9. WHEN a user swaps an Instance's main Component, THE Studio SHALL preserve Overrides whose target layers and properties exist in the new Component.

### Requirement 19: Prototyping — Interactions, Animations, and Flows

**User Story:** As a designer, I want to add interactions and transitions between frames, so that I can build clickable prototypes.

#### Acceptance Criteria

1. THE Studio SHALL allow adding one or more Interactions to a Layer, each pairing a Trigger with one or more Actions.
2. THE Studio SHALL support Triggers on-click/tap, on-drag, while-hovering, while-pressing, key/mouse-down, after-delay, and mouse-enter/leave/down/up.
3. THE Studio SHALL support Actions navigate-to (a Frame), back, open-overlay, swap-overlay, close-overlay, scroll-to, open-link, set-variable, and conditional (if/else on Variable or expression).
4. WHEN a navigate-to or overlay Action has an Animation, THE Studio SHALL support instant, dissolve, move-in/out, push, slide-in/out, and smart-animate with configurable easing curve and duration.
5. WHEN a user connects two Frames by dragging a prototype connection from a Layer to a target Frame, THE Studio SHALL create a navigate-to Interaction to that Frame.
6. THE Studio SHALL allow defining one or more Flows, each with a named Starting Point Frame.
7. WHERE an overlay Action is configured, THE Studio SHALL allow overlay position (centered, manual, or relative), background-behind options, and close-on-click-outside.
8. WHERE a Layer is marked fixed-position (sticky) within a scrolling Frame, THE Studio SHALL keep that Layer stationary while the Frame's content scrolls in Present Mode.
9. WHEN a user deletes a Frame that is a target of Interactions, THE Studio SHALL remove or invalidate the Interactions referencing it and inform the user.

### Requirement 20: Present Mode and Prototype Sharing

**User Story:** As a stakeholder, I want to run and share prototypes, so that I can experience and review the design interactively.

#### Acceptance Criteria

1. WHEN a user enters Present Mode, THE Studio SHALL render the selected Flow's Starting Point Frame and execute Interactions in response to user input.
2. WHEN an Interaction's Trigger fires in Present Mode, THE Studio SHALL perform its Actions, applying the configured Animation and easing.
3. WHERE a device frame is selected for a Flow, THE Studio SHALL render the prototype within that device's bezel and dimensions in Present Mode.
4. THE Studio SHALL provide scaling options in Present Mode to fit the Frame to screen, fill the screen, or show at actual size, and SHALL allow navigating to the previous or next Frame in the Flow.
5. WHERE the show-hotspot-hints option is used, THE Studio SHALL briefly highlight all interactive Layers on the current Frame.
6. WHEN a user shares a prototype link, THE Studio SHALL grant recipients Present-Mode access consistent with the Studio's Share Link roles and expiry rules.
7. WHILE in Present Mode, THE Studio SHALL allow viewers with at least commenter access to leave comments anchored to a Frame position, reusing the Studio's comment mechanism.

### Requirement 21: Rulers, Guides, and Measurement

**User Story:** As a designer, I want guides and measurement tools, so that I can position and inspect elements precisely.

#### Acceptance Criteria

1. WHEN a user drags from a ruler onto the Canvas, THE Studio SHALL create a horizontal or vertical Guide at the drop position on the current Page.
2. WHEN a user drags a Guide, THE Studio SHALL move it and display its current coordinate; and WHEN a user drags a Guide back onto the ruler, THE Studio SHALL remove it.
3. WHERE snapping to Guides is enabled, THE Studio SHALL snap moved and resized Layers to Guide lines.
4. WHEN a user selects a Layer and hovers another Layer with the measure modifier held, THE Studio SHALL display the pixel distances between the two Layers' edges.
5. WHEN a single Layer is selected, THE Studio SHALL display its distances to its parent Frame's edges.
6. WHERE pixel-preview mode is enabled, THE Canvas SHALL render the design rasterized to the pixel grid at 1x or 2x as selected.
7. THE Studio SHALL display the selection's width and height near the selection during resize.

### Requirement 22: Export and Slices

**User Story:** As a designer, I want flexible export settings and slices, so that I can produce production assets in multiple formats and scales.

#### Acceptance Criteria

1. THE Studio SHALL allow adding one or more Export Settings to any Layer, each specifying a format (PNG, JPG, SVG, PDF, or WebP), a scale or absolute size, and a filename suffix.
2. WHEN a user exports a Layer with multiple Export Settings, THE Studio SHALL produce one asset per Export Setting named with the Layer name and the setting's suffix.
3. WHEN the slice tool is active AND a user drags a region, THE Studio SHALL create a Slice Layer whose export bounds are the drawn region independent of any object bounds.
4. WHEN a user exports a Slice, THE Studio SHALL export exactly the content within the Slice's bounds.
5. WHEN a user exports a Frame, THE Studio SHALL export the Frame's rendered content clipped to its bounds at the requested format and scale.
6. WHEN a user exports a selection or an entire Page, THE Studio SHALL produce assets for each Layer that has Export Settings, or a single asset for the selection when requested.
7. WHERE SVG or PDF export is requested, THE Studio SHALL produce vector output that preserves paths, text, and gradients rather than rasterizing, subject to unsupported-effect fallbacks it reports to the user.
8. THE Studio SHALL offer export scale presets (1x, 2x, 3x, 4x, 0.5x) and allow custom scales.

### Requirement 23: Tool System, Contextual Toolbar, and Shortcuts

**User Story:** As a power user, I want a complete tool system with a contextual toolbar and Figma-equivalent shortcuts, so that I can work fast.

#### Acceptance Criteria

1. THE Studio SHALL provide selectable Tools: move, scale, frame, rectangle, ellipse, line, arrow, polygon, star, pen, pencil, text, hand (pan), comment, and slice.
2. WHEN a user presses a Tool's keyboard shortcut, THE Studio SHALL activate that Tool, and WHILE a drawing Tool is active, THE Canvas SHALL show the corresponding creation cursor.
3. WHEN a Tool other than move completes its primary action, THE Studio SHALL return to the move Tool unless the user has locked the Tool active.
4. THE Studio SHALL display a Contextual Toolbar whose controls reflect the current selection's Layer kinds or the active Tool, offering the most relevant property actions.
5. THE Studio SHALL provide keyboard shortcuts consistent with Figma conventions for tool selection, grouping/ungrouping, frame selection, boolean operations, toggling UI, zoom presets (zoom to fit, to selection, to 100%), and nudging.
6. WHEN a user opens the shortcut reference, THE Studio SHALL display the available shortcuts grouped by category.
7. WHEN a Tool or command is invoked from the Command Palette, THE Studio SHALL execute it identically to its shortcut and toolbar invocations, reusing the Studio's command registry.

### Requirement 24: Collaboration Extensions — Cursor Chat, Reactions, and Spotlight

**User Story:** As a collaborator, I want cursor chat, reactions, and spotlight, so that live sessions feel like Figma.

#### Acceptance Criteria

1. WHILE a collaboration session is active AND a user activates cursor chat, THE Studio SHALL display the user's typed message next to their cursor to all participants and clear it shortly after typing stops or on dismissal.
2. WHEN a user triggers an emoji reaction, THE Studio SHALL animate that emoji at the user's cursor position for all participants.
3. WHEN a user activates spotlight-me, THE Studio SHALL offer all other participants the option to follow that user's viewport, reusing the Studio's Follow Mode.
4. THE Studio SHALL display an avatar for each active participant and, on selecting a participant, SHALL offer to follow or jump to that participant.
5. THE collaboration extensions SHALL be restricted to participants with at least commenter access and same-organization membership, consistent with the Studio's realtime authorization.
6. THE cursor-chat messages and reactions SHALL be ephemeral and SHALL NOT be persisted to the Design or its version history.

### Requirement 25: Persistence and Data Model for Design Objects

**User Story:** As a platform engineer, I want a durable, org-isolated data model for the design objects, so that the richer canvas is stored consistently and compatibly.

#### Acceptance Criteria

1. THE Studio SHALL persist Pages, Layers (all kinds), Paints, Effects, transforms, constraints, Auto Layout, Layout Grids, Styles, Variable Collections/Variables/Modes, Component Properties/Variants, Interactions/Flows, Guides, and Export Settings, each scoped to the owning Design's Organization and enforced by Row-Level Security.
2. THE Studio SHALL serialize a Layer with its kind, name, parent, order index, geometry (position, size, rotation, flip), visibility, lock, fills, strokes, effects, opacity, blend mode, corner radii, and kind-specific data (vector network, text content/runs, image reference, resource config).
3. THE Studio SHALL remain backward compatible with existing Designs by loading legacy `DesignNode`/`DesignEdge`/`canvasJson` structures as `resource` Layers and reference/dependency relationships, and by continuing to serve `/api/v1/studio/*` and `/api/v1/designer/*`.
4. WHEN a Design created with Figma-Grade Canvas is opened by the legacy designer, THE Studio SHALL preserve the design-only data as additive fields so that saving from the legacy designer does not destroy it.
5. WHEN a Design is deleted, THE Studio SHALL remove or archive its Pages, Layers, Styles, Variables, Components, Interactions, Guides, and Export Settings in a single atomic operation so that no orphaned records remain.
6. THE Studio SHALL store all mutable design state in the collaboration CRDT document so that concurrent edits to Layers, Paints, text, and prototype data converge, consistent with the Studio's collaboration model.
7. THE Studio SHALL enforce that Layer ids and Page ids are unique within a Design, and that a Layer's parent reference never forms a cycle.

### Requirement 26: Terraform Interop with the Design Layer Model

**User Story:** As an infrastructure engineer, I want design layers and infrastructure resources to coexist, so that adding visual design elements never breaks code generation.

#### Acceptance Criteria

1. WHEN Terraform is generated, THE Studio SHALL include only `resource` Layers and their connectivity, and SHALL ignore purely visual Layers (shapes, text, images, vectors, frames used for grouping, sections, stickies, connectors that are not resource edges).
2. WHERE a `resource` Layer is nested inside a design Frame or Group that is not an infrastructure Container, THE Studio SHALL treat the visual nesting as non-semantic and SHALL NOT introduce a Terraform parent relationship from it.
3. WHERE an infrastructure Container relationship exists (per the Studio's container rules), THE Studio SHALL continue to emit the corresponding Terraform parent relationship regardless of any additional visual grouping.
4. WHEN a user converts a group of `resource` Layers into a design Component, THE Studio SHALL preserve each resource's type, Terraform name uniqueness, and configuration so that generation from any Instance remains valid.
5. THE Studio SHALL ensure that applying design-only properties (fills, effects, opacity, rotation, styles, variables) to a `resource` Layer does not change its generated Terraform.
6. WHEN the Studio imports Terraform, THE Studio SHALL create `resource` Layers within the current Page and SHALL not remove existing visual Layers unless the user chooses to replace the design.

### Requirement 27: Performance, Accessibility, and Security for the Design Tool

**User Story:** As a user, I want the richer canvas to stay fast, accessible, and safe, so that Figma parity does not compromise the platform's guarantees.

#### Acceptance Criteria

1. WHILE a Page contains up to 5000 Layers including vectors, text, and images, THE Canvas SHALL maintain an interactive frame rate of at least 30 frames per second during pan and zoom on the reference hardware profile.
2. WHEN a user edits a single Layer's property, THE Studio SHALL re-render only the affected Layer and any Layers whose appearance depends on it (for example, masked children or Auto Layout siblings) rather than the entire Canvas.
3. THE Studio SHALL virtualize rendering so that Layers outside or far from the Viewport are not fully rendered until near the Viewport.
4. THE Studio SHALL provide keyboard operability for tool selection, Layer selection and traversal of the Layer tree, moving and resizing Layers, editing text, and opening the properties for the selected Layer.
5. THE Studio SHALL assign an accessible name to each Layer conveying its name and Layer kind, and SHALL associate property validation messages with their fields.
6. WHEN the Studio renders or exports SVG produced from user-provided text, image metadata, or imported content, THE Studio SHALL sanitize the output so that it cannot embed active script or external references that execute (injection prevention).
7. WHERE an image or font is placed from an untrusted source, THE Studio SHALL validate its type and size and SHALL reject content that exceeds configured limits or fails validation.
8. THE Studio SHALL apply the Studio's Plan Quotas to design artifacts, enforcing limits on Pages per Design, Layers per Page, Styles, Variables, and Components per Organization, and SHALL inform the user which limit was reached when an action would exceed it.
