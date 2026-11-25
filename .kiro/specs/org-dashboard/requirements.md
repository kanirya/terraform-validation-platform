# Requirements Document

## Introduction

The Organization Dashboard is the primary landing page after login, providing an instant overview of the entire organization's infrastructure state. It aggregates workspace health, recent run activity, resource summaries, quick actions, team activity (admin-only), and cost overview into a single view. A dedicated backend endpoint serves all dashboard data in one call for performance. The dashboard respects team-based access control — non-admin users see statistics only for workspaces they have access to.

## Glossary

- **Dashboard_API**: The backend endpoint (`GET /api/v1/dashboard`) that aggregates all dashboard data into a single response, scoped to the requesting user's organization and workspace access.
- **Dashboard_Page**: The React page component that renders the organization dashboard UI, consuming data from the Dashboard_API.
- **Workspace_Health**: A derived status for each workspace based on its most recent run: `healthy` (last run succeeded), `errored` (last run failed), `running` (run in progress), or `idle` (never run).
- **Status_Card**: A visual UI element displaying a count and label for a specific Workspace_Health category, color-coded by status.
- **Run_Entry**: A row in the recent runs activity list showing workspace name, status badge, duration, triggering user, and timestamp.
- **Resource_Summary**: An aggregation of total managed resources across all accessible workspaces, derived from the latest plan analysis of each workspace's most recent successful run.
- **Quick_Actions**: A set of shortcut UI controls (buttons, dropdowns, links) enabling common operations directly from the Dashboard_Page.
- **Team_Activity_Panel**: An admin-only section displaying recent audit log entries, active team member count, and recent permission changes.
- **Cost_Overview_Panel**: A section displaying estimated monthly costs across all accessible workspaces, visible when cost estimation data is available.
- **Auto_Refresh**: A periodic mechanism that re-fetches dashboard data at a fixed interval without requiring manual user action.

## Requirements

### Requirement 1: Dashboard API Endpoint

**User Story:** As a platform user, I want a single API endpoint that returns all dashboard data, so that the dashboard loads quickly with one network call.

#### Acceptance Criteria

1. WHEN a GET request is made to `/api/v1/dashboard`, THE Dashboard_API SHALL return a JSON response containing workspace health counts, recent runs, resource summary, quick action data, and cost overview within a single payload.
2. WHILE the requesting user is a non-admin organization member, THE Dashboard_API SHALL include statistics only for workspaces the user has access to through team-based workspace assignments.
3. WHILE the requesting user is an organization admin, THE Dashboard_API SHALL include statistics for all workspaces in the organization.
4. WHEN a GET request is made to `/api/v1/dashboard`, THE Dashboard_API SHALL include the `teamActivity` section only when the requesting user has the `admin` role in the organization.
5. IF the requesting user has no valid authentication token, THEN THE Dashboard_API SHALL return HTTP 401 Unauthorized.
6. IF the requesting user does not belong to the organization in the current scope, THEN THE Dashboard_API SHALL return HTTP 403 Forbidden.

### Requirement 2: Workspace Health Overview

**User Story:** As a platform user, I want to see a summary of workspace health statuses at a glance, so that I can quickly identify infrastructure problems.

#### Acceptance Criteria

1. THE Dashboard_API SHALL return a `workspaceHealth` object containing `total`, `healthy`, `errored`, `running`, and `idle` integer counts.
2. WHEN a workspace's most recent run has status `Success`, THE Dashboard_API SHALL classify that workspace as `healthy`.
3. WHEN a workspace's most recent run has status `Failed` or `TimedOut`, THE Dashboard_API SHALL classify that workspace as `errored`.
4. WHEN a workspace's most recent run has status `Running` or `Queued`, THE Dashboard_API SHALL classify that workspace as `running`.
5. WHEN a workspace has no associated runs, THE Dashboard_API SHALL classify that workspace as `idle`.
6. THE Dashboard_Page SHALL render one Status_Card for each health category (`healthy`, `errored`, `running`, `idle`) displaying the count and a color-coded indicator.
7. THE Dashboard_Page SHALL display the total workspace count prominently above or alongside the Status_Cards.

### Requirement 3: Recent Runs Activity

**User Story:** As a platform user, I want to see the most recent runs across all my accessible workspaces, so that I can monitor ongoing and completed infrastructure changes.

#### Acceptance Criteria

1. THE Dashboard_API SHALL return a `recentRuns` array containing the 20 most recent runs across all accessible workspaces, ordered by creation time descending.
2. WHEN a run is included in the `recentRuns` array, THE Dashboard_API SHALL include the fields: `runId`, `workspaceId`, `workspaceName`, `status`, `durationMs`, `initiatedBy`, and `createdAt`.
3. THE Dashboard_Page SHALL render each Run_Entry displaying workspace name, a status badge color-coded by run status, duration in human-readable format, the triggering user name, and a relative timestamp.
4. WHEN a user clicks on a Run_Entry, THE Dashboard_Page SHALL navigate to the run detail page at the path `/app/{orgSlug}/workspaces/{workspaceId}/runs/{runId}`.
5. THE Dashboard_Page SHALL display an empty state message when the `recentRuns` array is empty.

### Requirement 4: Resource Summary

**User Story:** As a platform user, I want to see the total number of managed resources and a breakdown by resource type, so that I can understand the scale of managed infrastructure.

#### Acceptance Criteria

1. THE Dashboard_API SHALL return a `resourceSummary` object containing `totalResources` (integer) and `topResourceTypes` (array of `{ type, count }` objects).
2. THE Dashboard_API SHALL derive resource counts from the `planSummary` of the most recent successful run for each accessible workspace.
3. THE Dashboard_API SHALL include at most 10 entries in the `topResourceTypes` array, ordered by count descending.
4. THE Dashboard_Page SHALL display the total managed resource count and a list of the top resource types with their counts.
5. WHEN no workspaces have successful runs with plan data, THE Dashboard_Page SHALL display a zero count with an informational message.

### Requirement 5: Quick Actions

**User Story:** As a platform user, I want quick access to common actions from the dashboard, so that I can perform frequent tasks without navigating away.

#### Acceptance Criteria

1. THE Dashboard_Page SHALL display a "New Workspace" button that navigates to the workspace creation flow.
2. WHERE the user has the `operator` or `admin` role, THE Dashboard_Page SHALL display a "Trigger Run" dropdown listing accessible workspaces, allowing the user to select a workspace and trigger a run.
3. THE Dashboard_Page SHALL display a "Recent Workspaces" section listing up to 5 most recently updated accessible workspaces as clickable links.
4. WHEN the user clicks a workspace link in the "Recent Workspaces" section, THE Dashboard_Page SHALL navigate to the workspace detail page at `/app/{orgSlug}/workspaces/{workspaceId}`.
5. WHERE the user has the `viewer` role only, THE Dashboard_Page SHALL hide the "Trigger Run" dropdown.

### Requirement 6: Team Activity Panel (Admin Only)

**User Story:** As an organization admin, I want to see recent team and access activity on the dashboard, so that I can monitor security-relevant changes without navigating to the audit log.

#### Acceptance Criteria

1. WHILE the requesting user has the `admin` role, THE Dashboard_API SHALL return a `teamActivity` object containing `recentAuditEntries` (array), `activeMemberCount` (integer), and `recentPermissionChanges` (array).
2. THE Dashboard_API SHALL include the 10 most recent audit log entries in `recentAuditEntries`, each containing `action`, `actorName`, `targetUserName`, `teamName`, `workspaceName`, `details`, and `timestamp`.
3. THE Dashboard_API SHALL count active (non-deactivated) organization members for `activeMemberCount`.
4. THE Dashboard_API SHALL include the 5 most recent permission-related audit entries (actions: `workspace_access_granted`, `workspace_access_revoked`, `permissions_updated`, `org_role_changed`, `role_changed`) in `recentPermissionChanges`.
5. WHILE the user does not have the `admin` role, THE Dashboard_Page SHALL hide the Team_Activity_Panel entirely.
6. THE Dashboard_Page SHALL render each audit entry showing the action description, actor name, and relative timestamp.

### Requirement 7: Cost Overview Panel

**User Story:** As a platform user, I want to see estimated monthly costs across all workspaces, so that I can monitor infrastructure spending from the dashboard.

#### Acceptance Criteria

1. THE Dashboard_API SHALL return a `costOverview` object containing `totalMonthlyCost` (decimal), `currency` (string), and `topWorkspaces` (array of `{ workspaceId, workspaceName, monthlyCost }` objects).
2. THE Dashboard_API SHALL derive cost data from the `costEstimation` field of the most recent successful run report for each accessible workspace.
3. THE Dashboard_API SHALL include at most 5 entries in the `topWorkspaces` array, ordered by `monthlyCost` descending.
4. WHEN cost estimation data is available for at least one workspace, THE Dashboard_Page SHALL display the Cost_Overview_Panel showing total monthly cost and the top 5 most expensive workspaces.
5. WHEN no workspaces have cost estimation data, THE Dashboard_Page SHALL hide the Cost_Overview_Panel entirely.

### Requirement 8: Auto-Refresh

**User Story:** As a platform user, I want the dashboard to refresh automatically, so that I always see up-to-date infrastructure status without manually reloading.

#### Acceptance Criteria

1. THE Dashboard_Page SHALL re-fetch data from the Dashboard_API every 30 seconds using the Auto_Refresh mechanism.
2. WHEN an Auto_Refresh cycle completes, THE Dashboard_Page SHALL update all displayed data without causing a full page reload or losing scroll position.
3. WHEN an Auto_Refresh request fails due to a network error, THE Dashboard_Page SHALL retain the previously displayed data and retry on the next 30-second cycle.
4. WHEN the browser tab is not visible (document is hidden), THE Dashboard_Page SHALL pause the Auto_Refresh mechanism to conserve resources.

### Requirement 9: Dashboard Route and Navigation

**User Story:** As a platform user, I want the dashboard to be the first page I see after login, so that I get an immediate overview of my organization's infrastructure.

#### Acceptance Criteria

1. THE Dashboard_Page SHALL be accessible at the route `/app/{orgSlug}/dashboard`.
2. WHEN a user navigates to `/app/{orgSlug}` without a sub-path, THE application SHALL redirect to `/app/{orgSlug}/dashboard`.
3. THE Sidebar SHALL include a "Dashboard" navigation item with a `viewer` minimum role, positioned as the first item in the navigation list.
4. WHEN the user is on the Dashboard_Page, THE Sidebar SHALL highlight the "Dashboard" navigation item as active.

### Requirement 10: Dashboard Loading and Error States

**User Story:** As a platform user, I want clear feedback while the dashboard is loading or if an error occurs, so that I understand the current state of the page.

#### Acceptance Criteria

1. WHILE the Dashboard_API request is in progress, THE Dashboard_Page SHALL display skeleton loading placeholders for each dashboard section.
2. IF the Dashboard_API request fails, THEN THE Dashboard_Page SHALL display an error message with a "Retry" button.
3. WHEN the user clicks the "Retry" button, THE Dashboard_Page SHALL re-fetch data from the Dashboard_API.
