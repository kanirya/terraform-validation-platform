# Requirements Document

## Introduction

The Terraform Cloud UI is a complete frontend rebuild of the existing Terraform Validation Platform's React SPA. The current frontend provides a basic dashboard and run details view with minimal styling. This overhaul replaces it with a professional interface modeled after HCP Terraform Cloud's design patterns, including a persistent dark sidebar navigation, workspace-centric organization, run timeline visualizations, structured plan diffs, and a comprehensive design system. The frontend consumes the existing .NET backend REST API and SSE endpoints — no backend changes are required.

## Glossary

- **App_Shell**: The root layout component that renders the Sidebar, Top_Header, and content area, managing global navigation state and responsive behavior.
- **Sidebar**: The persistent left-side navigation panel with a dark background (#1A1C21) containing the Organization_Selector, navigation links, and collapse controls.
- **Organization_Selector**: A dropdown component at the top of the Sidebar that allows users to switch between organizations (mapped to the platform's environment groupings).
- **Top_Header**: The horizontal bar above the content area displaying Breadcrumbs, a notification bell icon, and a user avatar menu.
- **Breadcrumbs**: A navigation trail in the Top_Header showing the current location hierarchy (e.g., Organization > Workspaces > workspace-name > Runs).
- **Workspace**: A logical grouping representing a Terraform environment configuration (dev, qa, staging, prod), displayed as a named entity with associated runs, state, variables, and settings.
- **Workspace_List_Page**: The main landing page displaying all Workspaces in a filterable, searchable list or grid view.
- **Workspace_Detail_Page**: The detail view for a single Workspace, organized into tabs: Overview, Runs, State, Variables, and Settings.
- **Run_List**: A timeline-style list of Terraform runs within a Workspace, showing run ID, trigger source, status badge, timestamp, and duration.
- **Run_Detail_Page**: The detailed view of a single run, featuring a stage timeline visualization, structured plan diff, policy check results, cost estimation, and action buttons.
- **Run_Timeline**: A horizontal or vertical stage progression visualization on the Run_Detail_Page showing stages: Triggered, Planning, Plan Finished, Policy Check, Cost Estimation, Needs Confirmation, Applying, and Applied.
- **Plan_Diff_View**: A structured display of resource changes from a Terraform plan, color-coded by change type (green for create, yellow for update, red for destroy) with expandable before/after details.
- **Resource_Summary_Bar**: A horizontal bar showing counts of resources to be created, updated, and destroyed, displayed above the Plan_Diff_View.
- **Status_Badge**: A colored pill-shaped label indicating run status (Planning, Planned, Applying, Applied, Errored, Discarded, Cancelled, Policy Checked, Cost Estimated).
- **State_Page**: A tab within Workspace_Detail_Page showing current state version, resource list, and state version history.
- **Variables_Page**: A tab within Workspace_Detail_Page for managing Terraform variables and environment variables, with sensitive value masking.
- **Settings_Page**: A tab within Workspace_Detail_Page for workspace configuration including general settings, VCS connection, notifications, destruction, and team access.
- **Policy_Sets_Page**: An organization-level page listing policy sets with enforcement levels and per-workspace check results.
- **Design_Token**: A named value (color, spacing, radius, font) from the design system used consistently across all components.
- **Skeleton_Screen**: A placeholder UI rendered with animated gray shapes while data is loading, matching the layout of the expected content.
- **Toast_Notification**: A transient message that appears at the top-right of the viewport to inform users of events such as run completions or errors.
- **SSE_Client**: The EventSource-based client that receives real-time run status updates from the backend SSE endpoint.
- **Component_Library**: The set of reusable UI primitives (Button, Badge, Card, Table, Tabs, Modal, Dropdown, Tooltip) built with the Design_Token system.
- **View_Toggle**: A control that switches the Workspace_List_Page between grid layout and list layout.

## Requirements

### Requirement 1: Application Shell and Global Layout

**User Story:** As a platform user, I want a professional application shell with persistent navigation, so that I can move between sections efficiently and always know where I am in the application.

#### Acceptance Criteria

1. THE App_Shell SHALL render a fixed-position Sidebar on the left side and a Top_Header above the content area.
2. THE Sidebar SHALL use a dark background color (#1A1C21) with light text (#F7F8FA).
3. THE Sidebar SHALL display the Organization_Selector at the top, followed by navigation links for: Workspaces, Runs, Policy Sets, Registry, and Settings.
4. WHEN a user clicks a Sidebar navigation link, THE App_Shell SHALL navigate to the corresponding page and visually highlight the active link.
5. THE Top_Header SHALL display Breadcrumbs reflecting the current navigation path, a notification bell icon, and a user avatar.
6. WHEN the viewport width is below 1024 pixels, THE Sidebar SHALL collapse to an icon-only mode with a toggle button to expand.
7. WHEN the viewport width is below 768 pixels, THE Sidebar SHALL be hidden by default and accessible via a hamburger menu button in the Top_Header.
8. THE App_Shell SHALL use React Router for client-side routing between all pages.

### Requirement 2: Organization Selector

**User Story:** As a platform user, I want to switch between organizations from the sidebar, so that I can manage multiple organizational contexts without leaving the current view.

#### Acceptance Criteria

1. THE Organization_Selector SHALL render as a dropdown at the top of the Sidebar displaying the currently selected organization name.
2. WHEN a user clicks the Organization_Selector, THE Organization_Selector SHALL display a list of available organizations.
3. WHEN a user selects an organization, THE Organization_Selector SHALL update the application context and reload the Workspace_List_Page for the selected organization.
4. THE Organization_Selector SHALL persist the selected organization across page navigations within the session.

### Requirement 3: Workspace List Page

**User Story:** As a platform user, I want to see all my workspaces at a glance with their current status, so that I can quickly identify which environments need attention.

#### Acceptance Criteria

1. THE Workspace_List_Page SHALL display a list of Workspaces, each showing: workspace name, last run Status_Badge, resource count, and tags.
2. THE Workspace_List_Page SHALL display a search input that filters Workspaces by name in real time as the user types.
3. THE Workspace_List_Page SHALL display filter controls for filtering Workspaces by tag and by last run status.
4. THE Workspace_List_Page SHALL display a "New Workspace" button that opens a workspace creation form.
5. WHEN a user clicks a Workspace entry, THE Workspace_List_Page SHALL navigate to the Workspace_Detail_Page for that Workspace.
6. THE Workspace_List_Page SHALL display a View_Toggle allowing the user to switch between grid layout and list layout.
7. WHEN the View_Toggle is set to grid layout, THE Workspace_List_Page SHALL render Workspaces as cards in a responsive grid.
8. WHEN the View_Toggle is set to list layout, THE Workspace_List_Page SHALL render Workspaces as rows in a table with sortable columns.
9. Each Workspace entry SHALL display the Terraform version, execution mode, and last updated timestamp.

### Requirement 4: Workspace Detail Page — Overview Tab

**User Story:** As a platform user, I want a comprehensive overview of a workspace, so that I can assess its health and recent activity at a glance.

#### Acceptance Criteria

1. THE Workspace_Detail_Page SHALL display a tab bar with the following tabs: Overview, Runs, State, Variables, and Settings.
2. WHEN the Overview tab is active, THE Workspace_Detail_Page SHALL display the latest run summary including status, resource count, and duration.
3. WHEN the Overview tab is active, THE Workspace_Detail_Page SHALL display workspace health indicators including lock status and last successful run timestamp.
4. THE Workspace_Detail_Page SHALL display a metadata sidebar showing: Terraform version, execution mode, VCS connection status, and workspace tags.
5. WHEN the workspace is locked, THE Workspace_Detail_Page SHALL display a lock indicator with the locking run ID.
6. THE Workspace_Detail_Page SHALL display the workspace name and description in a header section above the tab bar.

### Requirement 5: Workspace Detail Page — Runs Tab

**User Story:** As a platform user, I want to browse all runs for a workspace in a timeline layout, so that I can track the history of infrastructure changes.

#### Acceptance Criteria

1. WHEN the Runs tab is active, THE Workspace_Detail_Page SHALL display the Run_List in a timeline-style layout with the most recent run at the top.
2. Each entry in the Run_List SHALL display: run ID (truncated), trigger source (VCS, API, or UI), Status_Badge, timestamp, and duration.
3. THE Run_List SHALL support the following Status_Badge values: Planning, Planned, Applying, Applied, Errored, Discarded, Cancelled, Policy Checked, and Cost Estimated.
4. THE Run_List SHALL display filter controls for filtering by run status and by date range.
5. WHEN a user clicks a run entry in the Run_List, THE Workspace_Detail_Page SHALL navigate to the Run_Detail_Page for that run.
6. THE Run_List SHALL display a "Queue Plan" button to trigger a new run for the workspace.

### Requirement 6: Run Detail Page — Timeline and Stages

**User Story:** As a platform user, I want to see the progression of a run through its stages, so that I can understand where the run is in its lifecycle and what happened at each stage.

#### Acceptance Criteria

1. THE Run_Detail_Page SHALL display a Run_Timeline visualization showing the following stages in order: Triggered, Planning, Plan Finished, Policy Check, Cost Estimation, Needs Confirmation, Applying, and Applied.
2. THE Run_Timeline SHALL visually distinguish completed stages, the current active stage, and pending stages using distinct colors and icons.
3. WHEN a user clicks a stage in the Run_Timeline, THE Run_Detail_Page SHALL scroll to the corresponding detail section for that stage.
4. WHILE a run is in progress, THE Run_Timeline SHALL update the active stage in real time via the SSE_Client.
5. IF a run enters the Errored status, THEN THE Run_Timeline SHALL highlight the failed stage in red and display an error indicator.

### Requirement 7: Run Detail Page — Plan Output and Diff View

**User Story:** As a platform user, I want to see structured, color-coded resource changes from a Terraform plan, so that I can quickly understand what will be created, modified, or destroyed.

#### Acceptance Criteria

1. THE Run_Detail_Page SHALL display a Resource_Summary_Bar showing the count of resources to be created (green), updated (yellow), and destroyed (red).
2. THE Plan_Diff_View SHALL display each resource change as a structured entry with the resource address, resource type, and change type.
3. THE Plan_Diff_View SHALL color-code resource changes: green (#2EB67D) for create, yellow (#ECB22E) for update, and red (#E01E5A) for destroy.
4. WHEN a user clicks a resource entry in the Plan_Diff_View, THE Plan_Diff_View SHALL expand to show before/after attribute details in a diff format.
5. THE Plan_Diff_View SHALL highlight added attributes in green, removed attributes in red, and changed attributes in yellow within the expanded diff.
6. THE Run_Detail_Page SHALL provide a toggle to switch between the structured Plan_Diff_View and a raw log output view.

### Requirement 8: Run Detail Page — Policy Check and Cost Estimation

**User Story:** As a platform user, I want to see policy check results and cost estimates for a run, so that I can assess compliance and financial impact before confirming changes.

#### Acceptance Criteria

1. THE Run_Detail_Page SHALL display a policy check results panel listing each policy evaluation with its rule name, affected resource, and pass/fail status.
2. WHEN all policy checks pass, THE Run_Detail_Page SHALL display a green compliance confirmation badge.
3. WHEN policy violations are detected, THE Run_Detail_Page SHALL display each violation with its severity level and description.
4. THE Run_Detail_Page SHALL display a cost estimation panel showing the total monthly cost, monthly cost delta, and a per-resource cost breakdown.
5. WHEN a cost spike is detected, THE Run_Detail_Page SHALL display a warning indicator in the cost estimation panel.

### Requirement 9: Run Detail Page — Actions

**User Story:** As a platform user, I want to take action on a run (confirm, discard, cancel), so that I can control the execution lifecycle from the UI.

#### Acceptance Criteria

1. WHEN a run is in the Needs Confirmation stage, THE Run_Detail_Page SHALL display a "Confirm & Apply" button and a "Discard Run" button.
2. WHEN a user clicks "Confirm & Apply", THE Run_Detail_Page SHALL send an apply confirmation request to the backend API and update the Run_Timeline to show the Applying stage.
3. WHEN a user clicks "Discard Run", THE Run_Detail_Page SHALL send a discard request to the backend API and update the Status_Badge to Discarded.
4. WHILE a run is in the Planning or Applying stage, THE Run_Detail_Page SHALL display a "Cancel Run" button.
5. WHEN a user clicks "Cancel Run", THE Run_Detail_Page SHALL send a cancellation request to the backend API and update the Status_Badge to Cancelled.
6. THE Run_Detail_Page SHALL disable action buttons after they are clicked and display a loading indicator until the API responds.

### Requirement 10: State Page

**User Story:** As a platform user, I want to view the current Terraform state and its history, so that I can understand what resources are managed and track state changes over time.

#### Acceptance Criteria

1. WHEN the State tab is active, THE State_Page SHALL display the current state version number, last updated timestamp, and the serial number.
2. THE State_Page SHALL display a list of resources from the current state, each showing the resource address and resource type.
3. THE State_Page SHALL display a state history list showing previous state versions with their version number, timestamp, and the run that produced them.
4. WHEN a user selects two state versions from the history, THE State_Page SHALL display a comparison view highlighting added, removed, and changed resources between the two versions.

### Requirement 11: Variables Page

**User Story:** As a platform user, I want to manage Terraform and environment variables for a workspace, so that I can configure execution parameters without editing code.

#### Acceptance Criteria

1. WHEN the Variables tab is active, THE Variables_Page SHALL display two sub-tabs: "Terraform Variables" and "Environment Variables".
2. THE Variables_Page SHALL display a list of variables with columns for key, value, category (terraform or environment), and sensitivity status.
3. WHEN a variable is marked as sensitive, THE Variables_Page SHALL mask the value with asterisks and provide a reveal toggle.
4. THE Variables_Page SHALL display an "Add Variable" button that opens a form for creating a new variable with fields for key, value, description, category, and a sensitive toggle.
5. WHEN a user clicks the edit icon on a variable row, THE Variables_Page SHALL display an inline edit form for that variable.
6. WHEN a user clicks the delete icon on a variable row, THE Variables_Page SHALL display a confirmation dialog before deleting the variable.
7. THE Variables_Page SHALL display a "Variable Sets" section listing any variable sets applied to the workspace.

### Requirement 12: Settings Page

**User Story:** As a platform user, I want to configure workspace settings, so that I can control execution behavior, notifications, and access permissions.

#### Acceptance Criteria

1. WHEN the Settings tab is active, THE Settings_Page SHALL display sections for: General, VCS Connection, Notifications, Destruction and Deletion, and Team Access.
2. THE General section SHALL display editable fields for workspace name, description, and execution mode (plan-only or local-apply).
3. THE VCS Connection section SHALL display the current VCS repository link, branch, and working directory, with controls to update or disconnect.
4. THE Notifications section SHALL display a list of configured notification destinations (email, Slack, webhook) with controls to add, edit, or remove.
5. THE Destruction and Deletion section SHALL display a "Queue Destroy Plan" button and a "Delete Workspace" button, each requiring a confirmation dialog with the workspace name typed to confirm.
6. THE Team Access section SHALL display a list of teams with their assigned permission levels and controls to add or modify team access.

### Requirement 13: Policy Sets Page

**User Story:** As a platform user, I want to view and manage organization-level policy sets, so that I can understand which policies are enforced and their results across workspaces.

#### Acceptance Criteria

1. THE Policy_Sets_Page SHALL display a list of policy sets, each showing: policy set name, enforcement level (advisory, soft-mandatory, hard-mandatory), and the number of workspaces attached.
2. WHEN a user clicks a policy set entry, THE Policy_Sets_Page SHALL display the policy set details including the list of individual policies and their descriptions.
3. THE Policy_Sets_Page SHALL display a summary of recent policy check results grouped by workspace, showing pass/fail counts.
4. THE Policy_Sets_Page SHALL display a "Create Policy Set" button that opens a form for defining a new policy set.

### Requirement 14: Design System and Tokens

**User Story:** As a developer, I want a consistent design system with defined tokens, so that all UI components share a unified visual language and are easy to maintain.

#### Acceptance Criteria

1. THE Component_Library SHALL define and use the following color Design_Tokens: sidebar background (#1A1C21), sidebar text (#F7F8FA), content background (#FFFFFF), success (#2EB67D), warning (#ECB22E), error (#E01E5A), and info (#36C5F0).
2. THE Component_Library SHALL use the Inter font family as the primary typeface, falling back to a system font stack (system-ui, -apple-system, sans-serif).
3. THE Component_Library SHALL use a 4px base spacing unit for all margin and padding values.
4. THE Component_Library SHALL use a border radius of 6px for card components and 4px for input components.
5. THE Component_Library SHALL include the following reusable components: Button (primary, secondary, danger variants), Badge, Card, Table, Tabs, Modal, Dropdown, and Tooltip.
6. THE Component_Library SHALL provide a Skeleton_Screen variant for each major content area (workspace list, run list, run detail, state list).
7. THE Component_Library SHALL provide empty state illustrations with descriptive text for pages with no data (no workspaces, no runs, no variables).

### Requirement 15: Status Badge System

**User Story:** As a platform user, I want visually distinct status badges for all run states, so that I can instantly identify the status of any run.

#### Acceptance Criteria

1. THE Status_Badge SHALL render with the following color mappings: Planning and Applying use info blue (#36C5F0), Planned and Policy Checked and Cost Estimated use warning yellow (#ECB22E), Applied use success green (#2EB67D), Errored use error red (#E01E5A), Discarded and Cancelled use neutral gray (#6B7280).
2. THE Status_Badge SHALL display the status text in a pill-shaped container with rounded corners and a semi-transparent background tint.
3. THE Status_Badge SHALL accept a status string and render the correct color mapping without requiring the caller to specify colors.

### Requirement 16: Real-Time Updates

**User Story:** As a platform user, I want live updates when runs are in progress, so that I do not need to manually refresh the page to see current status.

#### Acceptance Criteria

1. WHILE a run is in the Planning or Applying stage, THE SSE_Client SHALL maintain an active EventSource connection to the backend SSE endpoint for that run.
2. WHEN the SSE_Client receives a status update event, THE Run_Detail_Page SHALL update the Run_Timeline, Status_Badge, and stage details without a full page reload.
3. WHEN a run completes (Applied, Errored, Discarded, or Cancelled), THE SSE_Client SHALL close the EventSource connection for that run.
4. WHEN a run completes, THE App_Shell SHALL display a Toast_Notification indicating the run outcome (success or failure) with the run ID.
5. THE Run_List SHALL auto-refresh every 30 seconds when displayed, updating status badges for any runs that have changed.
6. IF the SSE connection is lost, THEN THE SSE_Client SHALL attempt to reconnect with exponential backoff up to a maximum of 3 retries.

### Requirement 17: Loading and Error States

**User Story:** As a platform user, I want clear feedback when data is loading or when errors occur, so that I understand the application state and can take corrective action.

#### Acceptance Criteria

1. WHILE data is being fetched for any page, THE App_Shell SHALL display a Skeleton_Screen matching the layout of the expected content.
2. IF an API request fails, THEN THE App_Shell SHALL display an error message with the HTTP status code and a "Retry" button.
3. IF an API request fails due to a network error, THEN THE App_Shell SHALL display a "Connection lost" message with an automatic retry countdown.
4. WHEN a page has no data to display (empty workspace list, empty run list), THE App_Shell SHALL display an empty state illustration with a descriptive message and a call-to-action button.

### Requirement 18: Accessibility

**User Story:** As a platform user, I want the interface to be accessible via keyboard and screen readers, so that all users can operate the platform regardless of input method or assistive technology.

#### Acceptance Criteria

1. THE App_Shell SHALL support full keyboard navigation, allowing users to reach all interactive elements using Tab, Shift+Tab, Enter, and Escape keys.
2. THE Sidebar SHALL support keyboard navigation with arrow keys to move between navigation items and Enter to activate.
3. All interactive elements (buttons, links, inputs, dropdowns) SHALL have visible focus indicators that meet a minimum contrast ratio of 3:1 against adjacent colors.
4. THE Component_Library SHALL use semantic HTML elements (nav, main, header, button, table) and ARIA attributes (aria-label, aria-expanded, aria-current, role) for all components.
5. THE Status_Badge SHALL include an aria-label attribute describing the status for screen reader users.
6. All images and icons SHALL have descriptive alt text or aria-label attributes, or be marked as aria-hidden when decorative.

### Requirement 19: Responsive Design

**User Story:** As a platform user, I want the interface to work well on different screen sizes, so that I can use the platform on desktop, tablet, and mobile devices.

#### Acceptance Criteria

1. THE App_Shell SHALL define three responsive breakpoints: desktop (1024px and above), tablet (768px to 1023px), and mobile (below 768px).
2. WHEN the viewport is at the desktop breakpoint, THE App_Shell SHALL display the Sidebar in full expanded mode alongside the content area.
3. WHEN the viewport is at the tablet breakpoint, THE Sidebar SHALL collapse to icon-only mode, expanding the content area.
4. WHEN the viewport is at the mobile breakpoint, THE Sidebar SHALL be hidden and accessible via a hamburger menu, and the content area SHALL occupy the full viewport width.
5. THE Workspace_List_Page grid layout SHALL adjust the number of columns based on viewport width: 3 columns on desktop, 2 on tablet, and 1 on mobile.
6. THE Run_Timeline SHALL switch from a horizontal layout on desktop to a vertical layout on mobile.

### Requirement 20: Client-Side Routing and Navigation

**User Story:** As a platform user, I want URL-based navigation, so that I can bookmark pages, share links, and use browser back/forward buttons.

#### Acceptance Criteria

1. THE App_Shell SHALL use React Router with the following route structure: `/workspaces` for the Workspace_List_Page, `/workspaces/:id` for the Workspace_Detail_Page, `/workspaces/:id/runs/:runId` for the Run_Detail_Page, `/policy-sets` for the Policy_Sets_Page, and `/settings` for organization-level settings.
2. WHEN a user navigates using the browser back or forward buttons, THE App_Shell SHALL render the correct page without a full page reload.
3. THE Breadcrumbs SHALL update to reflect the current route and provide clickable links to each ancestor route.
4. WHEN a user navigates to an undefined route, THE App_Shell SHALL display a 404 page with a link to the Workspace_List_Page.
