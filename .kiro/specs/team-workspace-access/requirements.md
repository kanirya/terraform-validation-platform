# Requirements Document

## Introduction

This feature implements a team-based workspace access control system for the Terraform Cloud-like platform. It enables organization admins to grant teams granular permissions on specific workspaces, controls what users can see and do in the UI based on their team memberships, and provides an "Access" tab on the workspace detail page for managing team assignments. The system builds on existing Team, TeamMember, and TeamWorkspaceAccess entities, adding backend authorization enforcement, workspace-scoped permission resolution, and frontend permission-aware rendering.

## Glossary

- **Access_Control_System**: The backend and frontend subsystem that resolves, enforces, and displays workspace-level permissions derived from team memberships.
- **Workspace_Permission_Resolver**: The backend service that computes a user's effective permissions on a workspace by aggregating all TeamWorkspaceAccess records from the user's team memberships.
- **Access_Tab**: The UI tab on the WorkspaceDetailPage that displays and manages which teams have access to the workspace and their permission levels.
- **Permission_Guard**: A frontend component or hook that conditionally renders UI elements (tabs, buttons, actions) based on the current user's resolved workspace permissions.
- **Effective_Permissions**: The merged set of granular permissions (canPlan, canApply, canDestroy, canManageVariables, canManageSettings, canDelete) a user holds on a workspace, computed as the union (most-permissive) across all team assignments.
- **Access_Level**: A coarse permission tier on TeamWorkspaceAccess: "admin", "write", "plan", or "read".
- **Organization_Admin**: A user with the "admin" role on OrganizationMember, who can manage team-workspace assignments.
- **Team_Workspace_Assignment**: A TeamWorkspaceAccess record linking a Team to a WorkspaceEntity with specific permissions.

## Requirements

### Requirement 1: Resolve Effective Workspace Permissions for a User

**User Story:** As a platform user, I want the system to compute my effective permissions on a workspace from all my team memberships, so that I receive the most permissive access granted by any of my teams.

#### Acceptance Criteria

1. WHEN a user requests access to a workspace, THE Workspace_Permission_Resolver SHALL query all TeamWorkspaceAccess records where the team contains the user as a member and the workspace matches the requested workspace.
2. WHEN multiple TeamWorkspaceAccess records exist for the same user-workspace pair across different teams, THE Workspace_Permission_Resolver SHALL merge permissions using a most-permissive (OR) strategy for each boolean permission flag (canPlan, canApply, canDestroy, canManageVariables, canManageSettings, canDelete).
3. WHEN multiple TeamWorkspaceAccess records exist with different accessLevel values, THE Workspace_Permission_Resolver SHALL select the highest accessLevel using the hierarchy: admin > write > plan > read.
4. WHEN no TeamWorkspaceAccess record exists for any of the user's teams on the requested workspace, THE Workspace_Permission_Resolver SHALL return an empty permission set with no access granted.
5. WHEN the user holds the Organization_Admin role, THE Workspace_Permission_Resolver SHALL grant full permissions on all workspaces within that organization regardless of team assignments.

### Requirement 2: Enforce Workspace Permissions on Backend API Endpoints

**User Story:** As a platform operator, I want the backend to enforce workspace-level permissions on all workspace actions, so that users cannot perform operations they are not authorized for.

#### Acceptance Criteria

1. WHEN a user calls the trigger-run endpoint for a workspace, THE Access_Control_System SHALL verify the user has canPlan permission before allowing the operation.
2. WHEN a user calls the apply endpoint for a workspace, THE Access_Control_System SHALL verify the user has canApply permission before allowing the operation.
3. WHEN a user calls the destroy-resources endpoint for a workspace, THE Access_Control_System SHALL verify the user has canDestroy permission before allowing the operation.
4. WHEN a user calls the variables endpoints (create, update, delete) for a workspace, THE Access_Control_System SHALL verify the user has canManageVariables permission before allowing the operation.
5. WHEN a user calls the workspace settings endpoints (update, delete workspace) for a workspace, THE Access_Control_System SHALL verify the user has canManageSettings or canDelete permission respectively before allowing the operation.
6. IF a user lacks the required permission for a workspace action, THEN THE Access_Control_System SHALL return an HTTP 403 Forbidden response with a descriptive error message.
7. WHEN a user calls the workspace list endpoint, THE Access_Control_System SHALL return only workspaces where the user has at least read-level access through team membership or is an Organization_Admin.

### Requirement 3: Provide a Workspace Permissions API Endpoint

**User Story:** As a frontend developer, I want an API endpoint that returns the current user's effective permissions on a specific workspace, so that the UI can render permission-aware controls.

#### Acceptance Criteria

1. WHEN a GET request is made to the workspace permissions endpoint with a workspace ID, THE Access_Control_System SHALL return the user's Effective_Permissions object containing accessLevel, canPlan, canApply, canDestroy, canManageVariables, canManageSettings, and canDelete.
2. WHEN the user has no access to the requested workspace, THE Access_Control_System SHALL return an HTTP 403 Forbidden response.
3. THE Access_Control_System SHALL include the list of team names that contribute to the user's access on the workspace in the permissions response.

### Requirement 4: Manage Team-Workspace Assignments via Access Tab

**User Story:** As an organization admin, I want an "Access" tab on the workspace detail page where I can assign teams and configure their granular permissions, so that I can control who can do what on each workspace.

#### Acceptance Criteria

1. WHEN an Organization_Admin navigates to the workspace detail page, THE Access_Tab SHALL be visible as a tab alongside existing tabs (Overview, Runs, State, Variables, Settings).
2. WHEN the Access_Tab is opened, THE Access_Tab SHALL display a list of all teams currently assigned to the workspace with their accessLevel and granular permission flags.
3. WHEN the Organization_Admin clicks "Add Team" on the Access_Tab, THE Access_Tab SHALL display a dropdown of teams from the organization that are not already assigned to the workspace.
4. WHEN the Organization_Admin selects a team and configures permissions, THE Access_Tab SHALL call the assign-team-workspace API endpoint to create the Team_Workspace_Assignment.
5. WHEN the Organization_Admin modifies permissions for an existing Team_Workspace_Assignment, THE Access_Tab SHALL call the update-workspace-access API endpoint to persist the changes.
6. WHEN the Organization_Admin removes a team from the workspace, THE Access_Tab SHALL call the revoke-workspace-access API endpoint and remove the team from the displayed list.
7. WHEN a non-admin user navigates to the workspace detail page, THE Access_Tab SHALL not be visible.

### Requirement 5: Render Workspace UI Elements Based on Permissions

**User Story:** As a platform user, I want the workspace detail page to show only the tabs, buttons, and actions I am authorized to use, so that I have a clear and uncluttered interface.

#### Acceptance Criteria

1. WHEN a user with only read-level Effective_Permissions views a workspace, THE Permission_Guard SHALL display only the Overview, Runs, and State tabs.
2. WHEN a user has canManageVariables permission, THE Permission_Guard SHALL display the Variables tab on the workspace detail page.
3. WHEN a user has canManageSettings permission, THE Permission_Guard SHALL display the Settings tab on the workspace detail page.
4. WHEN a user has canPlan permission, THE Permission_Guard SHALL display the "Trigger Run" button on the workspace overview tab.
5. WHEN a user lacks canApply permission, THE Permission_Guard SHALL hide the "Confirm & Apply" action on run detail pages for that workspace.
6. WHEN a user lacks canDestroy permission, THE Permission_Guard SHALL hide the "Destroy Resources" button in the workspace settings tab.

### Requirement 6: Filter Workspace Listing by Team Access

**User Story:** As a platform user, I want to see only the workspaces my teams have access to in the workspace listing, so that I am not overwhelmed by workspaces I cannot interact with.

#### Acceptance Criteria

1. WHEN a non-admin user requests the workspace list, THE Access_Control_System SHALL return only workspaces where at least one of the user's teams has a TeamWorkspaceAccess record.
2. WHEN an Organization_Admin requests the workspace list, THE Access_Control_System SHALL return all workspaces in the organization.
3. WHEN a user belongs to multiple teams with access to the same workspace, THE Access_Control_System SHALL return the workspace only once in the listing.

### Requirement 7: Provide a Frontend Hook for Workspace Permissions

**User Story:** As a frontend developer, I want a React hook that fetches and caches the current user's workspace permissions, so that components can easily check permissions without redundant API calls.

#### Acceptance Criteria

1. THE Permission_Guard SHALL expose a `useWorkspacePermissions(workspaceId)` hook that returns the user's Effective_Permissions for the specified workspace.
2. WHEN the hook is called with a workspace ID, THE Permission_Guard SHALL fetch permissions from the workspace permissions API endpoint and cache the result using the existing React Query infrastructure.
3. WHEN the hook is loading permissions, THE Permission_Guard SHALL return a loading state so that components can display appropriate loading indicators.
4. IF the permissions API returns a 403 response, THEN THE Permission_Guard SHALL return an empty permission set indicating no access.

### Requirement 8: Update Team-Workspace Access Permissions

**User Story:** As an organization admin, I want to update the granular permissions of an existing team-workspace assignment, so that I can adjust access levels as team responsibilities change.

#### Acceptance Criteria

1. WHEN an Organization_Admin changes the accessLevel of a Team_Workspace_Assignment, THE Access_Control_System SHALL update the accessLevel field and persist the change.
2. WHEN an Organization_Admin toggles individual permission flags (canPlan, canApply, canDestroy, canManageVariables, canManageSettings, canDelete), THE Access_Control_System SHALL update only the changed flags and persist the changes.
3. WHEN a Team_Workspace_Assignment is updated, THE Access_Tab SHALL reflect the updated permissions immediately without requiring a page reload.

### Requirement 9: Display Access Summary on Team Detail View

**User Story:** As an organization admin, I want to see which workspaces a team has access to and what permissions they hold from the team detail view, so that I can audit team access from the team management page.

#### Acceptance Criteria

1. WHEN an Organization_Admin views a team's detail on the TeamManagementPage, THE Access_Control_System SHALL display the list of workspaces assigned to the team with their accessLevel and granular permission badges.
2. WHEN an Organization_Admin clicks "Assign Workspace" on the team detail view, THE Access_Control_System SHALL display a workspace picker showing unassigned workspaces from the organization.
3. WHEN an Organization_Admin removes a workspace assignment from the team detail view, THE Access_Control_System SHALL revoke the Team_Workspace_Assignment and update the displayed list.
