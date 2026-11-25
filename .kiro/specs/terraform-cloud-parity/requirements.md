# Requirements Document

## Introduction

This feature brings the Terraform Validation Platform closer to Terraform Cloud feature parity by adding four capabilities: (1) Variable Sets — shared variable groups assignable to multiple workspaces to eliminate credential and configuration duplication, (2) Drift Detection — scheduled automatic refresh-only plans that detect out-of-band infrastructure changes and notify users, (3) Run Triggers — workspace chaining that automatically triggers downstream plans when an upstream workspace applies successfully, and (4) UI Polish — systematic improvements to loading states, empty states, typography, breadcrumbs, and error feedback across the application.

## Glossary

- **Variable_Set**: A named, reusable collection of variables that can be applied to one or more workspaces or globally across an organization.
- **Variable_Set_Variable**: A single key-value entry within a Variable_Set, having the same structure as a WorkspaceVariable (key, value, category, sensitive, description).
- **Variable_Set_Service**: The backend service responsible for creating, updating, deleting, and resolving Variable_Sets and their assignments.
- **Variable_Merger**: The component that combines workspace-level variables with all applicable Variable_Set variables at run execution time, applying precedence rules.
- **Drift_Detector**: The backend service that schedules and executes refresh-only plans to detect infrastructure drift on configured workspaces.
- **Drift_Schedule**: The per-workspace configuration that controls whether drift detection is enabled and at what interval it runs.
- **Drift_Report**: The entity that records the results of a drift detection run, including drifted resource details and detection timestamp.
- **Run_Trigger**: A configured relationship between a source workspace and a destination workspace, where a successful apply on the source triggers a plan on the destination.
- **Run_Trigger_Service**: The backend service that evaluates run trigger conditions and initiates downstream plans.
- **Skeleton_Screen**: A placeholder UI pattern that shows the shape of content while data is loading, replacing spinners.
- **Empty_State**: A UI pattern displayed when a list or page has no data, providing guidance and optional call-to-action.
- **Breadcrumb_Navigation**: The hierarchical path indicator at the top of pages showing the user's location within the application.
- **Toast_Notification**: A transient UI message that provides feedback about completed actions or errors.
- **Workspace**: A configured Terraform working directory scoped to an organization, as defined by WorkspaceEntity.
- **Pipeline_Orchestrator**: The existing service that coordinates all stages of a Run.
- **Notification_Service**: The existing backend service that creates and delivers in-app notifications.

## Requirements

### Requirement 1: Variable Set CRUD

**User Story:** As an organization admin, I want to create, read, update, and delete variable sets with a name, description, and scope, so that I can manage shared variable groups centrally.

#### Acceptance Criteria

1. THE Variable_Set_Service SHALL store each Variable_Set with the following fields: id, organizationId, name, description, scope (global or workspace-specific), createdAt, and updatedAt.
2. WHEN an admin creates a Variable_Set with scope "global", THE Variable_Set_Service SHALL make the Variable_Set applicable to all workspaces within the organization.
3. WHEN an admin creates a Variable_Set with scope "workspace-specific", THE Variable_Set_Service SHALL require at least one workspace assignment before the Variable_Set becomes active.
4. WHEN an admin updates a Variable_Set name or description, THE Variable_Set_Service SHALL persist the changes and update the updatedAt timestamp.
5. WHEN an admin deletes a Variable_Set, THE Variable_Set_Service SHALL remove the Variable_Set, all its Variable_Set_Variables, and all workspace assignments.
6. IF a Variable_Set creation request has an empty name, THEN THE Variable_Set_Service SHALL return a validation error with a descriptive message.
7. IF a Variable_Set creation request uses a name that already exists within the same organization, THEN THE Variable_Set_Service SHALL return a conflict error.

### Requirement 2: Variable Set Variables

**User Story:** As an organization admin, I want to add, edit, and remove variables within a variable set, so that I can define shared credentials and configuration values once.

#### Acceptance Criteria

1. THE Variable_Set_Variable SHALL have the following fields: id, variableSetId, key, value, description, category ("terraform" or "environment"), sensitive, createdAt, and updatedAt.
2. WHEN an admin adds a variable to a Variable_Set, THE Variable_Set_Service SHALL persist the variable with the provided key, value, category, and sensitive flag.
3. WHEN an admin updates a variable within a Variable_Set, THE Variable_Set_Service SHALL persist the new value and update the updatedAt timestamp.
4. WHEN an admin removes a variable from a Variable_Set, THE Variable_Set_Service SHALL delete the variable from the Variable_Set.
5. IF a variable is marked as sensitive, THEN THE Variable_Set_Service SHALL mask the value in all API responses after initial creation, returning "***" in place of the actual value.
6. IF a variable key already exists within the same Variable_Set, THEN THE Variable_Set_Service SHALL return a conflict error.
7. THE Variable_Set_Service SHALL support both "terraform" and "environment" category values for Variable_Set_Variables.

### Requirement 3: Variable Set Workspace Assignment

**User Story:** As an organization admin, I want to assign variable sets to specific workspaces, so that only relevant workspaces receive the shared variables.

#### Acceptance Criteria

1. WHEN an admin assigns a Variable_Set to a workspace, THE Variable_Set_Service SHALL create an association between the Variable_Set and the workspace.
2. WHEN an admin removes a workspace assignment from a Variable_Set, THE Variable_Set_Service SHALL delete the association.
3. THE Variable_Set_Service SHALL allow a single Variable_Set to be assigned to multiple workspaces.
4. THE Variable_Set_Service SHALL allow a single workspace to have multiple Variable_Sets assigned to it.
5. IF a Variable_Set with scope "global" is assigned, THEN THE Variable_Set_Service SHALL apply the Variable_Set to all workspaces without requiring explicit workspace assignments.
6. THE Variable_Set_Service SHALL expose an endpoint to list all Variable_Sets applicable to a given workspace (both global and explicitly assigned).

### Requirement 4: Variable Merging at Run Time

**User Story:** As a platform user, I want workspace variables and variable set variables to be merged automatically when a run executes, so that runs have access to all applicable configuration without manual duplication.

#### Acceptance Criteria

1. WHEN a run is initiated, THE Variable_Merger SHALL collect all variables from workspace-level variables and all applicable Variable_Sets (global and workspace-assigned).
2. THE Variable_Merger SHALL apply the following precedence order (highest to lowest): workspace variables, then workspace-specific Variable_Set variables (ordered by Variable_Set name alphabetically), then global Variable_Set variables (ordered by Variable_Set name alphabetically).
3. WHEN a variable key exists in both a Variable_Set and the workspace, THE Variable_Merger SHALL use the workspace variable value (workspace variables take precedence).
4. WHEN a variable key exists in multiple Variable_Sets, THE Variable_Merger SHALL use the value from the Variable_Set with higher precedence as defined by the ordering rules.
5. THE Variable_Merger SHALL pass the merged variable set to the execution engine as environment variables (for category "environment") and terraform variables (for category "terraform").
6. THE Variable_Merger SHALL log which Variable_Sets contributed variables to a run for audit purposes.

### Requirement 5: Drift Detection Configuration

**User Story:** As a workspace admin, I want to enable and configure drift detection on a per-workspace basis, so that I am alerted when infrastructure changes outside of Terraform.

#### Acceptance Criteria

1. THE Drift_Schedule SHALL store the following fields per workspace: workspaceId, enabled (boolean), intervalHours (1, 6, 12, or 24), lastRunAt, and nextRunAt.
2. WHEN an admin enables drift detection on a workspace, THE Drift_Detector SHALL schedule the first drift check based on the configured interval.
3. WHEN an admin disables drift detection on a workspace, THE Drift_Detector SHALL cancel any pending scheduled drift checks for that workspace.
4. WHEN an admin changes the drift detection interval, THE Drift_Detector SHALL recalculate the nextRunAt based on the new interval from the current time.
5. IF a drift detection enable request specifies an interval not in the allowed set (1, 6, 12, 24 hours), THEN THE Drift_Detector SHALL return a validation error.
6. THE Drift_Schedule SHALL default to disabled for all workspaces until explicitly enabled.

### Requirement 6: Drift Detection Execution

**User Story:** As a platform operator, I want the system to automatically run refresh-only plans on schedule to detect drift, so that infrastructure changes made outside Terraform are identified promptly.

#### Acceptance Criteria

1. WHEN the scheduled time for a drift check arrives, THE Drift_Detector SHALL execute a `terraform plan -refresh-only` operation against the workspace configuration.
2. WHEN the refresh-only plan detects changes (resources added, changed, or destroyed), THE Drift_Detector SHALL mark the workspace drift status as "drifted" and create a Drift_Report.
3. WHEN the refresh-only plan detects no changes, THE Drift_Detector SHALL mark the workspace drift status as "clean" and update the lastRunAt timestamp.
4. THE Drift_Report SHALL record: id, workspaceId, status ("drifted" or "clean"), totalResources, driftCount, driftedResources (list with address, changeType, and attribute details), and detectedAt timestamp.
5. WHEN drift is detected, THE Drift_Detector SHALL send a notification via the Notification_Service to all users with access to the workspace.
6. WHEN drift is detected, THE Drift_Detector SHALL fire any configured webhooks with event type "workspace:drift_detected".
7. IF the refresh-only plan execution fails (Terraform error), THEN THE Drift_Detector SHALL log the error, mark the drift check as "error", and schedule the next check at the normal interval.
8. THE Drift_Detector SHALL update the Drift_Schedule lastRunAt and nextRunAt after each execution regardless of outcome.

### Requirement 7: Drift Detection UI

**User Story:** As a workspace user, I want to see the drift status of my workspace and review drift reports, so that I can understand what changed and take corrective action.

#### Acceptance Criteria

1. THE workspace detail page SHALL display a drift status indicator showing "clean", "drifted", or "unknown" (never checked).
2. WHEN the workspace drift status is "drifted", THE workspace detail page SHALL display a warning banner with the drift detection timestamp and a link to the drift report.
3. THE workspace settings page SHALL provide controls to enable/disable drift detection and select the check interval.
4. THE workspace detail page SHALL provide a "Drift History" section listing recent Drift_Reports with date, status, and drift count.
5. WHEN a user clicks a Drift_Report entry, THE workspace detail page SHALL display the list of drifted resources with their addresses and change types.
6. THE workspace detail page SHALL provide a "Check Now" button that triggers an immediate drift detection run outside the normal schedule.

### Requirement 8: Run Trigger Configuration

**User Story:** As a platform admin, I want to configure run triggers between workspaces so that when one workspace applies successfully, dependent workspaces automatically start a plan.

#### Acceptance Criteria

1. THE Run_Trigger SHALL store the following fields: id, sourceWorkspaceId, destinationWorkspaceId, organizationId, createdAt, and createdBy.
2. WHEN an admin creates a Run_Trigger, THE Run_Trigger_Service SHALL validate that both source and destination workspaces exist within the same organization.
3. IF a Run_Trigger creation request specifies the same workspace as both source and destination, THEN THE Run_Trigger_Service SHALL return a validation error.
4. IF a Run_Trigger already exists for the same source-destination pair, THEN THE Run_Trigger_Service SHALL return a conflict error.
5. WHEN an admin deletes a Run_Trigger, THE Run_Trigger_Service SHALL remove the trigger configuration.
6. THE Run_Trigger_Service SHALL expose endpoints to list all Run_Triggers where a workspace is the source and where a workspace is the destination.
7. IF a Run_Trigger creation would create a circular dependency (A→B→C→A), THEN THE Run_Trigger_Service SHALL return a validation error describing the cycle.

### Requirement 9: Run Trigger Execution

**User Story:** As a platform user, I want downstream workspaces to automatically receive a plan when an upstream workspace applies successfully, so that multi-layer infrastructure stays coordinated.

#### Acceptance Criteria

1. WHEN a run completes with apply status "success" on a source workspace, THE Run_Trigger_Service SHALL initiate a plan-only run on each configured destination workspace.
2. THE Run_Trigger_Service SHALL set the initiatedBy field of triggered runs to "run-trigger:{sourceWorkspaceId}:{sourceRunId}" for traceability.
3. WHEN multiple Run_Triggers exist for the same source workspace, THE Run_Trigger_Service SHALL trigger all destination workspaces concurrently.
4. IF the destination workspace is locked, THEN THE Run_Trigger_Service SHALL queue the triggered run and execute it when the workspace is unlocked.
5. IF the triggered plan on a destination workspace fails, THEN THE Run_Trigger_Service SHALL send a notification to users with access to the destination workspace but SHALL NOT affect the source workspace run status.
6. THE Run_Trigger_Service SHALL record each trigger execution with: triggerId, sourceRunId, destinationRunId, triggeredAt, and status.

### Requirement 10: Run Trigger UI

**User Story:** As a workspace admin, I want a UI to manage run triggers showing which workspaces are upstream and downstream of my workspace, so that I can visualize and configure workspace dependencies.

#### Acceptance Criteria

1. THE workspace settings page SHALL include a "Run Triggers" section showing all triggers where the current workspace is a source or destination.
2. THE Run Triggers section SHALL display source triggers as "This workspace triggers:" with a list of destination workspace names.
3. THE Run Triggers section SHALL display destination triggers as "Triggered by:" with a list of source workspace names.
4. WHEN an admin clicks "Add Trigger", THE Run Triggers section SHALL present a workspace selector to choose the destination workspace.
5. WHEN an admin clicks "Remove" on a trigger, THE Run Triggers section SHALL prompt for confirmation before deleting the Run_Trigger.
6. THE Run Triggers section SHALL be accessible only to users with "admin" or "operator" role on the workspace.

### Requirement 11: Variable Set Management UI

**User Story:** As an organization admin, I want a dedicated UI page to manage variable sets, so that I can create, edit, and assign variable sets without using the API directly.

#### Acceptance Criteria

1. THE organization settings page SHALL include a "Variable Sets" section accessible to users with "admin" or "operator" role.
2. THE Variable Sets section SHALL display all Variable_Sets in the organization with their name, description, scope, variable count, and assigned workspace count.
3. WHEN an admin clicks "Create Variable Set", THE Variable Sets section SHALL open a form to enter name, description, and scope selection (global or workspace-specific).
4. WHEN an admin opens a Variable_Set detail view, THE Variable Sets section SHALL display all variables within the set with key, category, sensitive indicator, and edit/delete controls.
5. WHEN an admin opens a Variable_Set detail view with scope "workspace-specific", THE Variable Sets section SHALL display workspace assignment controls with a multi-select workspace picker.
6. THE Variable Sets section SHALL provide inline editing for variable values and the ability to add new variables to an existing set.
7. WHEN an admin deletes a Variable_Set from the UI, THE Variable Sets section SHALL prompt for confirmation explaining that all variables and assignments will be removed.

### Requirement 12: UI Loading States and Skeleton Screens

**User Story:** As a platform user, I want to see meaningful loading indicators while data is being fetched, so that the application feels responsive and professional.

#### Acceptance Criteria

1. WHILE data is loading on the workspace list page, THE Skeleton_Screen SHALL display placeholder cards matching the layout of workspace cards.
2. WHILE data is loading on the run detail page, THE Skeleton_Screen SHALL display placeholder blocks matching the layout of the run stages and output panels.
3. WHILE data is loading on any table view (teams, members, policy sets, variable sets), THE Skeleton_Screen SHALL display placeholder rows matching the table column structure.
4. THE Skeleton_Screen SHALL use a subtle pulse animation to indicate loading activity.
5. WHEN data loading fails, THE application SHALL display an error state with a descriptive message and a "Retry" button instead of the skeleton screen.

### Requirement 13: UI Empty States

**User Story:** As a platform user, I want to see helpful empty states when a list has no items, so that I understand what the section is for and how to get started.

#### Acceptance Criteria

1. WHEN the workspace list is empty, THE Empty_State SHALL display an illustration, a heading explaining the section purpose, and a "Create Workspace" call-to-action button.
2. WHEN the runs list for a workspace is empty, THE Empty_State SHALL display an illustration and a message explaining how to trigger a run.
3. WHEN the variable sets list is empty, THE Empty_State SHALL display an illustration and a "Create Variable Set" call-to-action button.
4. WHEN the run triggers list is empty, THE Empty_State SHALL display an illustration and a message explaining how run triggers work with a "Configure Trigger" call-to-action.
5. WHEN the drift history is empty, THE Empty_State SHALL display a message indicating no drift checks have been performed and a prompt to enable drift detection.
6. THE Empty_State component SHALL accept configurable illustration, heading, description, and optional action button props.

### Requirement 14: Breadcrumb Navigation

**User Story:** As a platform user, I want consistent breadcrumb navigation across all pages, so that I always know where I am and can navigate back to parent pages easily.

#### Acceptance Criteria

1. THE Breadcrumb_Navigation SHALL display on all pages below the top header, showing the hierarchical path from organization to the current page.
2. THE Breadcrumb_Navigation SHALL render each segment as a clickable link except the current page segment.
3. WHEN viewing a workspace detail page, THE Breadcrumb_Navigation SHALL show: Organization > Workspaces > {Workspace Name}.
4. WHEN viewing a run detail page, THE Breadcrumb_Navigation SHALL show: Organization > Workspaces > {Workspace Name} > Runs > {Run ID short}.
5. WHEN viewing organization settings sub-pages, THE Breadcrumb_Navigation SHALL show: Organization > Settings > {Section Name}.
6. THE Breadcrumb_Navigation SHALL truncate long workspace or organization names with an ellipsis after 30 characters while preserving the full name in a tooltip.

### Requirement 15: Error Handling and User Feedback

**User Story:** As a platform user, I want clear and consistent error messages and success confirmations, so that I understand the outcome of my actions.

#### Acceptance Criteria

1. WHEN an API request fails with a 4xx status, THE application SHALL display a Toast_Notification with the error message from the API response body.
2. WHEN an API request fails with a 5xx status, THE application SHALL display a Toast_Notification with a generic "Something went wrong. Please try again." message.
3. WHEN a create, update, or delete operation succeeds, THE application SHALL display a success Toast_Notification confirming the action (e.g., "Variable set created successfully").
4. THE Toast_Notification SHALL auto-dismiss after 5 seconds and provide a manual close button.
5. WHEN a form submission fails validation, THE application SHALL display inline error messages below the relevant form fields without clearing user input.
6. IF a network request times out after 30 seconds, THEN THE application SHALL display a Toast_Notification indicating a timeout and suggesting the user retry.

### Requirement 16: Variable Set API

**User Story:** As a platform integrator, I want REST API endpoints for managing variable sets, so that variable set management can be automated.

#### Acceptance Criteria

1. THE API SHALL provide a `GET /api/v1/variable-sets` endpoint that returns all Variable_Sets for the current organization with their variable count and workspace assignment count.
2. THE API SHALL provide a `POST /api/v1/variable-sets` endpoint that creates a new Variable_Set with name, description, scope, and optional initial variables.
3. THE API SHALL provide a `GET /api/v1/variable-sets/{id}` endpoint that returns a Variable_Set with all its variables and workspace assignments.
4. THE API SHALL provide a `PUT /api/v1/variable-sets/{id}` endpoint that updates a Variable_Set name, description, or scope.
5. THE API SHALL provide a `DELETE /api/v1/variable-sets/{id}` endpoint that deletes a Variable_Set and all associated data.
6. THE API SHALL provide a `POST /api/v1/variable-sets/{id}/variables` endpoint that adds a variable to a Variable_Set.
7. THE API SHALL provide a `PUT /api/v1/variable-sets/{id}/variables/{varId}` endpoint that updates a variable within a Variable_Set.
8. THE API SHALL provide a `DELETE /api/v1/variable-sets/{id}/variables/{varId}` endpoint that removes a variable from a Variable_Set.
9. THE API SHALL provide a `POST /api/v1/variable-sets/{id}/workspaces` endpoint that assigns workspaces to a Variable_Set.
10. THE API SHALL provide a `DELETE /api/v1/variable-sets/{id}/workspaces/{workspaceId}` endpoint that removes a workspace assignment.
11. IF an unauthenticated request is made to any variable set endpoint, THEN THE API SHALL return a 401 status code.
12. IF a non-admin/non-operator user attempts to create, update, or delete a Variable_Set, THEN THE API SHALL return a 403 status code.

### Requirement 17: Drift Detection API

**User Story:** As a platform integrator, I want REST API endpoints for managing drift detection configuration and viewing drift reports, so that drift detection can be automated and monitored externally.

#### Acceptance Criteria

1. THE API SHALL provide a `GET /api/v1/workspaces/{id}/drift-schedule` endpoint that returns the Drift_Schedule for a workspace.
2. THE API SHALL provide a `PUT /api/v1/workspaces/{id}/drift-schedule` endpoint that updates the drift detection configuration (enabled, intervalHours).
3. THE API SHALL provide a `POST /api/v1/workspaces/{id}/drift-check` endpoint that triggers an immediate drift detection run.
4. THE API SHALL provide a `GET /api/v1/workspaces/{id}/drift-reports` endpoint that returns paginated Drift_Reports for a workspace sorted by detectedAt descending.
5. THE API SHALL provide a `GET /api/v1/workspaces/{id}/drift-reports/{reportId}` endpoint that returns a single Drift_Report with full drifted resource details.
6. IF an unauthenticated request is made to any drift endpoint, THEN THE API SHALL return a 401 status code.

### Requirement 18: Run Trigger API

**User Story:** As a platform integrator, I want REST API endpoints for managing run triggers, so that workspace chaining can be configured programmatically.

#### Acceptance Criteria

1. THE API SHALL provide a `GET /api/v1/workspaces/{id}/run-triggers` endpoint that returns all Run_Triggers where the workspace is source or destination.
2. THE API SHALL provide a `POST /api/v1/run-triggers` endpoint that creates a new Run_Trigger with sourceWorkspaceId and destinationWorkspaceId.
3. THE API SHALL provide a `DELETE /api/v1/run-triggers/{id}` endpoint that deletes a Run_Trigger.
4. THE API SHALL provide a `GET /api/v1/run-triggers/{id}/executions` endpoint that returns paginated trigger execution history.
5. IF an unauthenticated request is made to any run trigger endpoint, THEN THE API SHALL return a 401 status code.
6. IF a non-admin/non-operator user attempts to create or delete a Run_Trigger, THEN THE API SHALL return a 403 status code.
