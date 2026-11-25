# Implementation Plan: Terraform Cloud UI

## Overview

Rebuild the Terraform Validation Platform frontend as a professional Terraform Cloud-style SPA using React 18 + TypeScript + Vite. Implementation proceeds bottom-up: design tokens and shared components first, then layout shell, then page-level features, then real-time updates and polish. Each task builds on the previous, ensuring no orphaned code.

## Tasks

- [x] 1. Project setup and design tokens
  - [x] 1.1 Install dependencies (react-router-dom, @tanstack/react-query) and add Inter font via Google Fonts link in `index.html`
    - _Requirements: 14.2, 20.1_
  - [x] 1.2 Create `packages/frontend/src/styles/tokens.css` with all CSS custom properties (colors, typography, spacing, radius, shadows, transitions, layout)
    - Define sidebar colors, content colors, text colors, semantic colors, status badge backgrounds, font sizes, spacing scale, border radii, shadows, transitions, sidebar/header dimensions
    - _Requirements: 14.1, 14.3, 14.4_
  - [x] 1.3 Create `packages/frontend/src/styles/global.css` importing tokens, setting box-sizing, font-family, and base resets
    - _Requirements: 14.2_
  - [x] 1.4 Create `packages/frontend/src/types/index.ts` with all frontend-only TypeScript interfaces (Workspace, Variable, PolicySet, Policy, StateVersion, StateResource, ToastNotification, RunDisplayStatus, RunStage, ChangeType, ResourceChange)
    - _Requirements: 14.1, 15.1_

- [x] 2. Shared component library
  - [x] 2.1 Create `Button.tsx` in `packages/frontend/src/components/common/` with primary, secondary, and danger variants, loading state, and disabled state
    - Use design tokens for colors, radii, and transitions
    - Include aria attributes and visible focus indicators
    - _Requirements: 14.5, 18.3, 18.4_
  - [x] 2.2 Create `Badge.tsx` (generic badge) and `StatusBadge.tsx` with pill shape, semi-transparent background tint, and automatic color mapping from status string
    - Implement the pure-function color mapping: Planning/Applying → info blue, Planned/Policy Checked/Cost Estimated → warning yellow, Applied → success green, Errored → error red, Discarded/Cancelled → neutral gray
    - Include aria-label for screen readers
    - _Requirements: 15.1, 15.2, 15.3, 18.5_
  - [x] 2.3 Create `Card.tsx`, `Table.tsx`, `Tabs.tsx` components using design tokens
    - Card: 6px border radius, shadow-sm
    - Table: sortable column headers, semantic `<table>` markup
    - Tabs: keyboard-navigable tab bar with aria-selected, role="tablist"/"tab"/"tabpanel"
    - _Requirements: 14.4, 14.5, 18.4_
  - [x] 2.4 Create `Modal.tsx`, `Dropdown.tsx`, `Tooltip.tsx` components
    - Modal: focus trap, Escape to close, aria-modal, overlay backdrop
    - Dropdown: keyboard arrow navigation, aria-expanded
    - Tooltip: aria-describedby, hover/focus trigger
    - _Requirements: 14.5, 18.1, 18.4_
  - [x] 2.5 Create `SkeletonScreen.tsx` with animated placeholder variants for workspace list, run list, run detail, and state list layouts
    - _Requirements: 14.6, 17.1_
  - [x] 2.6 Create `EmptyState.tsx` with illustration placeholder, descriptive text, and call-to-action button for no-data scenarios (no workspaces, no runs, no variables)
    - _Requirements: 14.7, 17.4_
  - [x] 2.7 Create `Toast.tsx` and a `ToastProvider` context for transient notifications (success, error, info, warning) positioned at top-right of viewport
    - _Requirements: 16.4_
  - [ ]* 2.8 Write unit tests for StatusBadge color mapping, Button variants, and Modal focus trap behavior
    - _Requirements: 15.1, 14.5, 18.1_

- [x] 3. Context providers and hooks
  - [x] 3.1 Create `packages/frontend/src/contexts/AuthContext.tsx` with user state, token management (localStorage), login/logout methods
    - _Requirements: 1.5_
  - [x] 3.2 Create `packages/frontend/src/contexts/OrgContext.tsx` with selected organization state, organization list, and session persistence
    - _Requirements: 2.3, 2.4_
  - [x] 3.3 Refactor existing `ThemeProvider.tsx` into `packages/frontend/src/contexts/ThemeContext.tsx` with dark/light toggle
    - _Requirements: 14.1_
  - [x] 3.4 Create `packages/frontend/src/hooks/useSSE.ts` — custom hook wrapping EventSource with reconnection logic (exponential backoff, max 3 retries), auto-close on run completion
    - _Requirements: 16.1, 16.3, 16.6_
  - [x] 3.5 Create `packages/frontend/src/hooks/useWorkspaces.ts` and `packages/frontend/src/hooks/useRuns.ts` as TanStack Query wrappers around the existing API client functions
    - _Requirements: 3.1, 5.1_
  - [ ]* 3.6 Write unit tests for useSSE reconnection logic and OrgContext session persistence
    - _Requirements: 16.6, 2.4_

- [x] 4. Checkpoint — Verify foundation
  - Ensure all tests pass, ask the user if questions arise.

- [x] 5. Application shell and routing
  - [x] 5.1 Rewrite `packages/frontend/src/main.tsx` with React Router v6 `BrowserRouter`, TanStack `QueryClientProvider`, AuthContext, OrgContext, ThemeContext, and ToastProvider wrapping the AppShell layout route
    - _Requirements: 1.8, 20.1_
  - [x] 5.2 Create `packages/frontend/src/components/layout/AppShell.tsx` with fixed Sidebar on the left, TopHeader above content, and `<Outlet>` for page content; manage sidebar collapse state
    - _Requirements: 1.1, 19.1_
  - [x] 5.3 Create `packages/frontend/src/components/layout/Sidebar.tsx` with dark background, OrgSelector at top, navigation links (Workspaces, Runs, Policy Sets, Registry, Settings), active link highlighting, three responsive modes (expanded/icon-only/hidden)
    - Support keyboard navigation with arrow keys between nav items
    - _Requirements: 1.2, 1.3, 1.4, 1.6, 1.7, 18.2, 19.2, 19.3, 19.4_
  - [x] 5.4 Create `packages/frontend/src/components/layout/TopHeader.tsx` with Breadcrumbs, notification bell icon, user avatar, and mobile hamburger menu button
    - _Requirements: 1.5, 1.7_
  - [x] 5.5 Create `packages/frontend/src/components/layout/Breadcrumbs.tsx` auto-generated from React Router route matches with clickable ancestor links
    - _Requirements: 1.5, 20.3_
  - [x] 5.6 Define route configuration: `/` → redirect to `/workspaces`, `/workspaces`, `/workspaces/:id`, `/workspaces/:id/runs/:runId`, `/policy-sets`, `/settings`, `*` → NotFoundPage
    - _Requirements: 20.1, 20.2, 20.4_
  - [x] 5.7 Create `packages/frontend/src/pages/NotFoundPage.tsx` with 404 message and link back to `/workspaces`
    - _Requirements: 20.4_
  - [ ]* 5.8 Write unit tests for Breadcrumbs generation from route matches and Sidebar responsive collapse behavior
    - _Requirements: 20.3, 1.6, 1.7_

- [x] 6. Organization Selector
  - [x] 6.1 Create `packages/frontend/src/components/layout/OrganizationSelector.tsx` as a dropdown in the Sidebar showing current org name, listing available orgs on click, updating OrgContext on selection
    - _Requirements: 2.1, 2.2, 2.3, 2.4_

- [x] 7. Workspace List Page
  - [x] 7.1 Create `packages/frontend/src/components/workspace/WorkspaceCard.tsx` displaying workspace name, last run StatusBadge, resource count, Terraform version, execution mode, last updated, and tags
    - _Requirements: 3.1, 3.9_
  - [x] 7.2 Create `packages/frontend/src/components/workspace/WorkspaceGrid.tsx` rendering WorkspaceCards in a responsive grid (3 cols desktop, 2 tablet, 1 mobile)
    - _Requirements: 3.7, 19.5_
  - [x] 7.3 Create `packages/frontend/src/pages/WorkspaceListPage.tsx` with search input (real-time name filter), tag filter dropdown, status filter dropdown, View_Toggle (grid/list), and "New Workspace" button
    - Grid view renders WorkspaceGrid; list view renders a sortable Table
    - Clicking a workspace navigates to `/workspaces/:id`
    - Uses useWorkspaces hook with SkeletonScreen for loading and EmptyState for no data
    - _Requirements: 3.1, 3.2, 3.3, 3.4, 3.5, 3.6, 3.7, 3.8, 3.9, 17.1, 17.4_
  - [ ]* 7.4 Write unit tests for workspace search filtering and View_Toggle switching
    - _Requirements: 3.2, 3.6_

- [x] 8. Workspace Detail Page — Tabs and Overview
  - [x] 8.1 Create `packages/frontend/src/pages/WorkspaceDetailPage.tsx` with workspace header (name, description), tab bar (Overview, Runs, State, Variables, Settings), and tab content rendering
    - _Requirements: 4.1, 4.6_
  - [x] 8.2 Implement Overview tab content: latest run summary (status, resource count, duration), health indicators (lock status, last successful run), metadata sidebar (Terraform version, execution mode, VCS status, tags)
    - Display lock indicator with locking run ID when workspace is locked
    - _Requirements: 4.2, 4.3, 4.4, 4.5_
  - [ ]* 8.3 Write unit tests for Overview tab rendering with locked/unlocked workspace states
    - _Requirements: 4.5_

- [x] 9. Workspace Detail Page — Runs Tab
  - [x] 9.1 Implement Runs tab content with Run_List in timeline-style layout (most recent first), each entry showing truncated run ID, trigger source, StatusBadge, timestamp, and duration
    - Include status and date range filter controls
    - Include "Queue Plan" button to trigger a new run
    - Clicking a run navigates to `/workspaces/:id/runs/:runId`
    - Uses useRuns hook with SkeletonScreen for loading
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.5, 5.6, 17.1_
  - [ ]* 9.2 Write unit tests for Run_List filtering by status and date range
    - _Requirements: 5.4_

- [x] 10. Run Detail Page
  - [x] 10.1 Create `packages/frontend/src/components/runs/RunTimeline.tsx` showing stage progression (Triggered → Planning → Plan Finished → Policy Check → Cost Estimation → Needs Confirmation → Applying → Applied) with completed/active/pending/error visual states; clickable stages scroll to detail sections; horizontal on desktop, vertical on mobile
    - _Requirements: 6.1, 6.2, 6.3, 6.5, 19.6_
  - [x] 10.2 Create `packages/frontend/src/components/runs/ResourceSummaryBar.tsx` showing create/update/destroy counts with green/yellow/red color coding
    - _Requirements: 7.1_
  - [x] 10.3 Create `packages/frontend/src/components/runs/PlanDiffView.tsx` with structured resource change entries (address, type, change type), color-coded by change type, expandable before/after attribute diffs, and highlighted added/removed/changed attributes
    - _Requirements: 7.2, 7.3, 7.4, 7.5_
  - [x] 10.4 Create `packages/frontend/src/components/runs/PolicyCheckPanel.tsx` listing policy evaluations with rule name, resource, pass/fail status; green compliance badge when all pass; violation details with severity when failures exist
    - _Requirements: 8.1, 8.2, 8.3_
  - [x] 10.5 Create `packages/frontend/src/components/runs/CostPanel.tsx` showing total monthly cost, monthly delta, per-resource cost breakdown, and cost spike warning indicator
    - _Requirements: 8.4, 8.5_
  - [x] 10.6 Create `packages/frontend/src/components/runs/RunActions.tsx` with conditional action buttons: "Confirm & Apply" + "Discard Run" at Needs Confirmation stage, "Cancel Run" during Planning/Applying; buttons disable on click with loading indicator; calls existing API client functions
    - _Requirements: 9.1, 9.2, 9.3, 9.4, 9.5, 9.6_
  - [x] 10.7 Create `packages/frontend/src/pages/RunDetailPage.tsx` composing RunTimeline, ResourceSummaryBar, PlanDiffView (with raw log toggle), PolicyCheckPanel, CostPanel, and RunActions; integrate useSSE for real-time timeline updates
    - _Requirements: 6.1, 6.4, 7.6, 16.2_
  - [ ]* 10.8 Write unit tests for RunTimeline stage progression, PlanDiffView expand/collapse, and RunActions button state logic
    - _Requirements: 6.2, 7.4, 9.1, 9.4_

- [x] 11. Checkpoint — Verify core pages
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 12. State Page
  - [ ] 12.1 Implement State tab content in WorkspaceDetailPage: current state version display (version number, serial, last updated), resource list (address, type), state history list (version, timestamp, run ID), and two-version comparison view highlighting added/removed/changed resources
    - _Requirements: 10.1, 10.2, 10.3, 10.4_
  - [ ]* 12.2 Write unit tests for state version comparison logic
    - _Requirements: 10.4_

- [ ] 13. Variables Page
  - [ ] 13.1 Implement Variables tab content in WorkspaceDetailPage: "Terraform Variables" and "Environment Variables" sub-tabs, variable list (key, value, category, sensitivity), sensitive value masking with reveal toggle, "Add Variable" button opening a creation form (key, value, description, category, sensitive toggle), inline edit on edit icon click, confirmation dialog on delete icon click, and "Variable Sets" section
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5, 11.6, 11.7_
  - [ ]* 13.2 Write unit tests for sensitive value masking/reveal and variable CRUD form validation
    - _Requirements: 11.3, 11.4_

- [ ] 14. Settings Page
  - [ ] 14.1 Implement Settings tab content in WorkspaceDetailPage with sections: General (editable name, description, execution mode), VCS Connection (repo, branch, working directory with update/disconnect), Notifications (destination list with add/edit/remove), Destruction and Deletion ("Queue Destroy Plan" and "Delete Workspace" buttons with name-confirmation dialogs), Team Access (team list with permission levels and add/modify controls)
    - _Requirements: 12.1, 12.2, 12.3, 12.4, 12.5, 12.6_
  - [ ]* 14.2 Write unit tests for destruction confirmation dialog requiring exact workspace name match
    - _Requirements: 12.5_

- [ ] 15. Policy Sets Page
  - [ ] 15.1 Create `packages/frontend/src/pages/PolicySetsPage.tsx` displaying policy set list (name, enforcement level, workspace count), expandable detail view (individual policies with descriptions), recent policy check results summary grouped by workspace, and "Create Policy Set" button with creation form
    - _Requirements: 13.1, 13.2, 13.3, 13.4_
  - [ ]* 15.2 Write unit tests for policy set list rendering and enforcement level display
    - _Requirements: 13.1_

- [ ] 16. Real-time updates and auto-refresh
  - [ ] 16.1 Wire useSSE into RunDetailPage to update RunTimeline and StatusBadge in real time during active runs; close connection on run completion; show Toast notification on run completion (success/failure with run ID)
    - _Requirements: 16.1, 16.2, 16.3, 16.4_
  - [ ] 16.2 Add 30-second auto-refresh interval to Run_List (Runs tab) using TanStack Query's refetchInterval to update status badges for changed runs
    - _Requirements: 16.5_
  - [ ]* 16.3 Write unit tests for SSE event handling updating RunTimeline state and Toast notification triggering on run completion
    - _Requirements: 16.2, 16.4_

- [ ] 17. Loading and error states
  - [ ] 17.1 Add SkeletonScreen loading states to all pages (WorkspaceListPage, RunDetailPage, State tab, Variables tab) matching expected content layout
    - _Requirements: 17.1_
  - [ ] 17.2 Add error handling: display error message with HTTP status code and "Retry" button on API failure; display "Connection lost" message with auto-retry countdown on network errors
    - _Requirements: 17.2, 17.3_
  - [ ] 17.3 Add EmptyState components to all list views (workspace list, run list, variables list) with descriptive messages and call-to-action buttons
    - _Requirements: 17.4_

- [ ] 18. Accessibility pass
  - [ ] 18.1 Ensure full keyboard navigation across all pages: Tab/Shift+Tab for focus traversal, Enter to activate, Escape to close modals/dropdowns; verify Sidebar arrow-key navigation
    - _Requirements: 18.1, 18.2_
  - [ ] 18.2 Audit and add semantic HTML elements (nav, main, header, button, table) and ARIA attributes (aria-label, aria-expanded, aria-current, role) across all components; ensure all icons have alt text or aria-hidden
    - _Requirements: 18.4, 18.6_
  - [ ] 18.3 Verify visible focus indicators on all interactive elements meet 3:1 contrast ratio; add focus-visible styles where missing
    - _Requirements: 18.3_

- [ ] 19. Responsive design pass
  - [ ] 19.1 Verify and fix responsive behavior at all three breakpoints (desktop ≥1024px, tablet 768–1023px, mobile <768px): Sidebar modes, workspace grid columns, RunTimeline orientation, content area width
    - _Requirements: 19.1, 19.2, 19.3, 19.4, 19.5, 19.6_

- [x] 20. Final checkpoint — Full integration verification
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirement clauses for traceability
- The existing API client (`packages/frontend/src/api/client.ts`) is reused as-is — new TanStack Query hooks wrap the existing functions
- Checkpoints at tasks 4, 11, and 20 ensure incremental validation
- All components use CSS custom properties from `tokens.css` for consistent theming
