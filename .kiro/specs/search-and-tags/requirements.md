# Requirements Document

## Introduction

This spec covers two related features for the Terraform Validation Platform: (1) an organization-wide Run History Search & Filtering page, and (2) Workspace Tag Management with backend-supported filtering. Together they give operators and admins better visibility into runs across all workspaces and the ability to organize workspaces with tags.

The existing `RunsTab` shows workspace-specific runs. This feature adds a dedicated org-wide "Runs" page accessible from the sidebar. The existing `WorkspaceListPage` has a client-side tag filter dropdown; this feature adds backend persistence and API support for tags, plus a management UI.

## Glossary

- **Runs_Page**: The new org-wide page accessible from the sidebar that displays runs across all workspaces with advanced search, filtering, sorting, and pagination.
- **Search_Service**: The backend service (`SearchService`) that queries runs from the repository, applies text search, filters, sorting, and pagination.
- **Runs_Controller**: The API controller (`RunsController`) exposing the `/api/v1/runs/search` endpoint.
- **Workspace_Entity**: The domain entity representing a workspace, stored in PostgreSQL via EF Core.
- **Workspaces_Controller**: The API controller (`WorkspacesController`) exposing workspace CRUD and listing endpoints.
- **Tag_Service**: The backend component responsible for managing workspace tags — adding, removing, listing, and autocomplete.
- **Workspace_List_Page**: The existing frontend page that lists workspaces with client-side filtering.
- **Settings_Tab**: The workspace settings tab where tag management UI is rendered.
- **Sidebar**: The main navigation sidebar component that holds links to org-scoped pages.

## Requirements

### Requirement 1: Org-Wide Runs Page in Sidebar

**User Story:** As a viewer, I want a dedicated "Runs" page in the sidebar, so that I can see runs across all workspaces in my organization without navigating into each workspace individually.

#### Acceptance Criteria

1. THE Sidebar SHALL include a "Runs" navigation item visible to users with the viewer role or above.
2. WHEN a user navigates to the Runs_Page, THE Runs_Page SHALL display a paginated table of runs from all workspaces in the current organization.
3. THE Runs_Page SHALL display the following columns for each run: run ID (truncated), workspace name, environment, status, initiated by, created date, and duration.

### Requirement 2: Full-Text Search on Runs

**User Story:** As a viewer, I want to search runs by text across multiple fields, so that I can quickly find a specific run.

#### Acceptance Criteria

1. THE Runs_Page SHALL provide a text search input field.
2. WHEN a user enters a search query, THE Search_Service SHALL match the query against run ID, workspace name, environment name, status, and initiated-by fields.
3. WHEN a search query is provided, THE Runs_Page SHALL display only runs matching the query.

### Requirement 3: Advanced Run Filtering

**User Story:** As a viewer, I want to filter runs by status, date range, workspace, and environment, so that I can narrow down results to what I care about.

#### Acceptance Criteria

1. THE Runs_Page SHALL provide filter controls for status, date range, workspace, and environment.
2. WHEN a status filter is selected, THE Search_Service SHALL return only runs matching one of the selected statuses (Success, Failed, Running, Queued, Cancelled, TimedOut).
3. WHEN a date range filter is applied, THE Search_Service SHALL return only runs with a created date within the specified range (inclusive).
4. WHEN a workspace filter is selected, THE Search_Service SHALL return only runs belonging to the selected workspace.
5. WHEN an environment filter is selected, THE Search_Service SHALL return only runs matching the selected environment.
6. WHEN multiple filters are applied simultaneously, THE Search_Service SHALL return only runs satisfying all active filters (AND logic).

### Requirement 4: Run Sorting

**User Story:** As a viewer, I want to sort runs by created date, duration, or status, so that I can organize results in a meaningful order.

#### Acceptance Criteria

1. THE Runs_Page SHALL allow sorting by created date, duration, and status columns.
2. WHEN a sort column is selected, THE Search_Service SHALL return results ordered by that column in the requested direction (ascending or descending).
3. THE Runs_Page SHALL default to sorting by created date descending.

### Requirement 5: Pagination with Configurable Page Size

**User Story:** As a viewer, I want paginated results with a configurable page size, so that I can browse large result sets efficiently.

#### Acceptance Criteria

1. THE Runs_Page SHALL display pagination controls showing current page, total pages, and navigation buttons (previous, next).
2. THE Runs_Page SHALL provide a page size selector with options of 10, 25, 50, and 100.
3. WHEN a page or page size is changed, THE Search_Service SHALL return the corresponding slice of results along with the total count.
4. THE Search_Service SHALL default to page 1 with a page size of 25.

### Requirement 6: Enhanced Search API Endpoint

**User Story:** As a developer, I want the search API to support workspace filtering, full-text search across multiple fields, and sorting by duration, so that the frontend can implement the org-wide runs page.

#### Acceptance Criteria

1. THE Runs_Controller search endpoint SHALL accept an optional workspace ID filter parameter.
2. THE Runs_Controller search endpoint SHALL accept a general-purpose text query parameter that searches across run ID, workspace name, environment, status, and initiated-by fields.
3. THE Search_Service SHALL support sorting by the "duration" field in addition to existing "createdAt" and "status" fields.
4. THE Search_Service SHALL scope results to the current organization context.

### Requirement 7: Add Tags Property to Workspace Entity

**User Story:** As a developer, I want the WorkspaceEntity to persist a list of tags, so that workspaces can be categorized and filtered by tags.

#### Acceptance Criteria

1. THE Workspace_Entity SHALL include a Tags property of type `List<string>`.
2. THE Workspace_Entity SHALL persist Tags as a JSON column in PostgreSQL.
3. WHEN a workspace is created without tags, THE Workspace_Entity SHALL default Tags to an empty list.

### Requirement 8: Tag Management API

**User Story:** As an admin, I want API endpoints to add and remove tags on workspaces, so that I can organize workspaces programmatically.

#### Acceptance Criteria

1. WHEN an admin sends a PUT request to update workspace tags, THE Workspaces_Controller SHALL replace the workspace's tags with the provided list.
2. WHEN a non-admin user attempts to modify tags, THE Workspaces_Controller SHALL return a 403 Forbidden response.
3. THE Workspaces_Controller SHALL validate that each tag is a non-empty string with a maximum length of 50 characters containing only lowercase alphanumeric characters, hyphens, and underscores.
4. IF a tag fails validation, THEN THE Workspaces_Controller SHALL return a 400 Bad Request response with a descriptive error message.
5. THE Workspaces_Controller SHALL limit the number of tags per workspace to 20.

### Requirement 9: Tag Autocomplete API

**User Story:** As an admin, I want tag suggestions from existing tags in the organization, so that I can reuse tags consistently across workspaces.

#### Acceptance Criteria

1. THE Workspaces_Controller SHALL expose a GET endpoint that returns all distinct tags used across workspaces in the current organization.
2. WHEN a prefix query parameter is provided, THE Tag_Service SHALL return only tags starting with the specified prefix (case-insensitive).
3. THE Tag_Service SHALL return tags sorted alphabetically.

### Requirement 10: Backend Tag Filtering for Workspace List

**User Story:** As a viewer, I want to filter the workspace list by tags on the server side, so that filtering works correctly with pagination and large workspace counts.

#### Acceptance Criteria

1. THE Workspaces_Controller list endpoint SHALL accept an optional tags query parameter (comma-separated list of tags).
2. WHEN tags are provided, THE Workspaces_Controller SHALL return only workspaces that contain all specified tags (AND logic).
3. WHEN no tags parameter is provided, THE Workspaces_Controller SHALL return all workspaces (existing behavior preserved).

### Requirement 11: Tag Management UI on Workspace Settings

**User Story:** As an admin, I want a tag management section on the workspace settings tab, so that I can add and remove tags through the UI.

#### Acceptance Criteria

1. THE Settings_Tab SHALL display a "Tags" section showing the workspace's current tags as removable chips.
2. WHEN an admin clicks the remove button on a tag chip, THE Settings_Tab SHALL remove that tag and persist the change via the API.
3. THE Settings_Tab SHALL provide a text input with autocomplete suggestions from existing organization tags.
4. WHEN an admin types in the tag input, THE Settings_Tab SHALL display matching tag suggestions from the Tag_Service.
5. WHEN an admin submits a new tag (via Enter key or selecting a suggestion), THE Settings_Tab SHALL add the tag and persist the change via the API.
6. WHILE a user has a viewer or operator role, THE Settings_Tab SHALL display tags as read-only (no add/remove controls).

### Requirement 12: Bulk Tag Operations

**User Story:** As an admin, I want to add a tag to multiple workspaces at once, so that I can efficiently organize workspaces in bulk.

#### Acceptance Criteria

1. THE Workspace_List_Page SHALL provide a bulk selection mode with checkboxes on each workspace row.
2. WHEN one or more workspaces are selected, THE Workspace_List_Page SHALL display a "Add Tag" bulk action button.
3. WHEN the admin clicks "Add Tag", THE Workspace_List_Page SHALL display a tag input with autocomplete.
4. WHEN the admin submits a tag in the bulk action, THE Workspace_List_Page SHALL send API requests to add the tag to each selected workspace.
5. IF any bulk tag operation fails, THEN THE Workspace_List_Page SHALL display an error toast identifying which workspaces failed.
6. WHEN all bulk operations complete successfully, THE Workspace_List_Page SHALL display a success toast and refresh the workspace list.
