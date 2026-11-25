# Requirements Document

## Introduction

This feature completes the access management system for the Terraform Validation Platform, closing all gaps between the existing backend API and the frontend UI. The backend already supports team CRUD, team member add/remove, team-workspace assignment with granular permissions, workspace permission resolution via OR-merge, and org member management. The frontend is missing critical UI for team member management (add/remove/role change), user-centric access views, cross-entity navigation (add user to team from Users page), and access audit logging. This spec covers the remaining frontend work and the new backend endpoints needed to deliver a complete, professional IAM experience comparable to Terraform Cloud, GitHub, or AWS IAM.

## Glossary

- **Platform**: The Terraform Validation Platform full-stack application (ASP.NET 8 backend + React/TypeScript frontend)
- **Team_Management_Page**: The frontend page at `/:orgSlug/teams` that displays teams, team members, and workspace assignments
- **User_Management_Page**: The frontend page at `/:orgSlug/users` that displays organization members, their roles, and team assignments
- **Profile_Page**: The frontend page at `/:orgSlug/profile` that displays the current user's personal information and access summary
- **Access_Tab**: The existing workspace detail tab that manages team-workspace assignments and granular permissions
- **Member_Picker**: A searchable dropdown component that displays eligible organization members who are not already in the target team
- **Team_Picker**: A searchable dropdown component that displays teams the selected user is not already a member of
- **Effective_Access_Summary**: A read-only view showing a user's workspace access derived from all team memberships, including contributing team names and merged permission flags
- **Access_Audit_Log**: A persistent record of permission-related changes including team membership changes, workspace access grants/revocations, role changes, and permission flag modifications
- **Org_Admin**: A user with the "admin" role on OrganizationMember, who has full access to all management operations
- **Team_Manager**: A user with the "manager" role on TeamMember, who can manage members and workspace assignments within that team
- **Team_Member_Role**: The role a user holds within a team: "manager" or "member"
- **Org_Role**: The role a user holds within an organization: "admin", "operator", or "viewer"
- **Permission_Flags**: The six boolean granular permissions on TeamWorkspaceAccess: canPlan, canApply, canDestroy, canManageVariables, canManageSettings, canDelete
- **API_Client**: The frontend TypeScript module (`api/client.ts`) that wraps all backend API calls

## Requirements

### Requirement 1: Team Member Management UI on Teams Page

**User Story:** As an organization admin, I want to add and remove members from teams directly on the Teams page, so that I can manage team composition without leaving the team context.

#### Acceptance Criteria

1. WHEN an Org_Admin views a team's detail panel on the Team_Management_Page, THE Platform SHALL display an "Add Member" button below the members list.
2. WHEN the Org_Admin clicks "Add Member", THE Platform SHALL display a Member_Picker dropdown showing all active organization members who are not already members of the selected team.
3. WHEN the Org_Admin selects a user from the Member_Picker, THE Platform SHALL call the POST `/api/v1/teams/{teamId}/members` endpoint with the selected user's ID and the default role "member".
4. WHEN the add-member API call succeeds, THE Team_Management_Page SHALL refresh the team detail panel to display the newly added member without requiring a full page reload.
5. WHEN an Org_Admin clicks a "Remove" action on a team member row, THE Platform SHALL display a confirmation prompt before calling the DELETE `/api/v1/teams/{teamId}/members/{userId}` endpoint.
6. WHEN the remove-member API call succeeds, THE Team_Management_Page SHALL remove the member from the displayed list without requiring a full page reload.
7. IF the add-member API call returns an error indicating the user is already a team member, THEN THE Platform SHALL display a descriptive error message to the Org_Admin.

### Requirement 2: Team Member Role Management

**User Story:** As an organization admin, I want to change a team member's role between "manager" and "member" from the Teams page, so that I can delegate team management responsibilities.

#### Acceptance Criteria

1. WHEN an Org_Admin views the members list in a team detail panel, THE Team_Management_Page SHALL display each member's current Team_Member_Role in an editable dropdown with options "manager" and "member".
2. WHEN the Org_Admin changes a member's role via the dropdown, THE Platform SHALL call the PUT `/api/v1/teams/{teamId}/members/{userId}` endpoint with the new role value.
3. WHEN the role update API call succeeds, THE Team_Management_Page SHALL reflect the updated role immediately without requiring a full page reload.
4. IF the role update API call fails, THEN THE Platform SHALL revert the dropdown to the previous role value and display a descriptive error message.

### Requirement 3: Backend Endpoint for Updating Team Member Role

**User Story:** As a frontend developer, I want a backend endpoint to update a team member's role, so that the UI can change roles without removing and re-adding the member.

#### Acceptance Criteria

1. WHEN a PUT request is made to `/api/v1/teams/{teamId}/members/{userId}` with a JSON body containing a "role" field, THE Platform SHALL update the TeamMember record's Role property to the provided value.
2. IF the provided role value is not "manager" or "member", THEN THE Platform SHALL return an HTTP 400 Bad Request response with a descriptive error message.
3. IF no TeamMember record exists for the given teamId and userId combination, THEN THE Platform SHALL return an HTTP 404 Not Found response.
4. WHEN the role update succeeds, THE Platform SHALL return an HTTP 200 response with the updated teamId, userId, and role.

### Requirement 4: Backend Endpoint for Listing Eligible Team Members

**User Story:** As a frontend developer, I want a backend endpoint that returns organization members who are not already in a specific team, so that the Member_Picker can display only eligible users.

#### Acceptance Criteria

1. WHEN a GET request is made to `/api/v1/teams/{teamId}/available-members`, THE Platform SHALL return a list of active organization members who do not have a TeamMember record for the specified team.
2. THE Platform SHALL include each eligible member's userId, email, fullName, and current Org_Role in the response.
3. IF the team does not exist, THEN THE Platform SHALL return an HTTP 404 Not Found response.
4. THE Platform SHALL scope the query to the organization that owns the specified team.

### Requirement 5: Add User to Team from Users Page

**User Story:** As an organization admin, I want to add a user to a team directly from the Users page, so that I can manage team assignments from the user-centric view without navigating to the Teams page.

#### Acceptance Criteria

1. WHEN an Org_Admin views a user's row on the User_Management_Page, THE Platform SHALL display an "Add to Team" action button or menu item.
2. WHEN the Org_Admin clicks "Add to Team", THE Platform SHALL display a Team_Picker dropdown showing all teams in the organization that the selected user is not already a member of.
3. WHEN the Org_Admin selects a team from the Team_Picker, THE Platform SHALL call the POST `/api/v1/teams/{teamId}/members` endpoint with the user's ID and the default role "member".
4. WHEN the add-to-team API call succeeds, THE User_Management_Page SHALL refresh the user's team list to display the newly assigned team without requiring a full page reload.
5. IF the user is already a member of all teams in the organization, THEN THE Team_Picker SHALL display a message indicating no available teams.

### Requirement 6: Remove User from Team via Users Page

**User Story:** As an organization admin, I want to remove a user from a team directly from the Users page, so that I can revoke team access from the user-centric view.

#### Acceptance Criteria

1. WHEN an Org_Admin views a user's row on the User_Management_Page, THE Platform SHALL display each team the user belongs to with a "Remove" action next to each team name.
2. WHEN the Org_Admin clicks "Remove" on a team assignment, THE Platform SHALL display a confirmation prompt before calling the DELETE `/api/v1/teams/{teamId}/members/{userId}` endpoint.
3. WHEN the remove-from-team API call succeeds, THE User_Management_Page SHALL remove the team from the user's displayed team list without requiring a full page reload.

### Requirement 7: User Effective Access Summary on Users Page

**User Story:** As an organization admin, I want to see a summary of each user's effective workspace permissions on the Users page, so that I can audit what workspaces a user can access and through which teams.

#### Acceptance Criteria

1. WHEN an Org_Admin expands or selects a user row on the User_Management_Page, THE Platform SHALL display an Effective_Access_Summary section showing all workspaces the user has access to.
2. THE Effective_Access_Summary SHALL display for each workspace: the workspace name, the merged Access_Level, the active Permission_Flags, and the list of contributing team names.
3. WHEN the user is an Org_Admin, THE Effective_Access_Summary SHALL display a badge indicating "Full Access (Org Admin)" instead of listing individual workspace permissions.
4. WHEN the user has no team memberships, THE Effective_Access_Summary SHALL display a message indicating the user has no workspace access.

### Requirement 8: Backend Endpoint for User Effective Access Summary

**User Story:** As a frontend developer, I want a backend endpoint that returns all effective workspace permissions for a specific user, so that the Users page can display a complete access summary.

#### Acceptance Criteria

1. WHEN a GET request is made to `/api/v1/organizations/{orgId}/members/{userId}/effective-access`, THE Platform SHALL return a list of workspace access records for the specified user.
2. THE Platform SHALL compute each workspace's effective permissions by merging all TeamWorkspaceAccess records from the user's team memberships using the OR-merge strategy for Permission_Flags and the highest Access_Level.
3. THE Platform SHALL include for each workspace: workspaceId, workspaceName, accessLevel, canPlan, canApply, canDestroy, canManageVariables, canManageSettings, canDelete, and a list of contributing team names.
4. WHEN the user is an Org_Admin, THE Platform SHALL return a single entry indicating full admin access across all workspaces.
5. IF the user has no team-based workspace access and is not an Org_Admin, THEN THE Platform SHALL return an empty list.

### Requirement 9: Profile Page Access Summary

**User Story:** As a platform user, I want to see my own team memberships and effective workspace permissions on my Profile page, so that I understand what I can access and why.

#### Acceptance Criteria

1. WHEN a user navigates to the Profile_Page, THE Platform SHALL display a "My Teams" section listing all teams the user belongs to with the user's Team_Member_Role in each team.
2. WHEN a user navigates to the Profile_Page, THE Platform SHALL display a "My Workspace Access" section showing the user's Effective_Access_Summary.
3. THE "My Workspace Access" section SHALL display for each workspace: the workspace name, the merged Access_Level, the active Permission_Flags displayed as badges, and the contributing team names.
4. WHEN the user is an Org_Admin, THE Profile_Page SHALL display a badge indicating "Organization Admin — Full Access" at the top of the access summary.
5. WHEN the user has no team memberships, THE Profile_Page SHALL display a message indicating the user is not assigned to any teams and has no workspace access.


### Requirement 10: Backend Endpoint for Current User Access Summary

**User Story:** As a frontend developer, I want a backend endpoint that returns the current authenticated user's team memberships and effective workspace permissions, so that the Profile page can display the user's own access summary.

#### Acceptance Criteria

1. WHEN a GET request is made to `/api/v1/auth/my-access`, THE Platform SHALL return the authenticated user's team memberships and effective workspace permissions scoped to the current organization.
2. THE Platform SHALL include for each team membership: teamId, teamName, and the user's Team_Member_Role.
3. THE Platform SHALL include for each accessible workspace: workspaceId, workspaceName, accessLevel, all Permission_Flags, and contributing team names.
4. WHEN the authenticated user is an Org_Admin, THE Platform SHALL include an isOrgAdmin flag set to true in the response.

### Requirement 11: Access Audit Log Backend

**User Story:** As an organization admin, I want the platform to record all permission-related changes, so that I can review who changed what access and when for compliance and troubleshooting.

#### Acceptance Criteria

1. WHEN a team member is added to a team, THE Platform SHALL create an Access_Audit_Log entry recording the action "member_added", the team ID, the added user ID, the acting user ID, and the timestamp.
2. WHEN a team member is removed from a team, THE Platform SHALL create an Access_Audit_Log entry recording the action "member_removed", the team ID, the removed user ID, the acting user ID, and the timestamp.
3. WHEN a team member's role is changed, THE Platform SHALL create an Access_Audit_Log entry recording the action "role_changed", the team ID, the target user ID, the previous role, the new role, the acting user ID, and the timestamp.
4. WHEN a team-workspace assignment is created, THE Platform SHALL create an Access_Audit_Log entry recording the action "workspace_access_granted", the team ID, the workspace ID, the access level, the acting user ID, and the timestamp.
5. WHEN a team-workspace assignment is revoked, THE Platform SHALL create an Access_Audit_Log entry recording the action "workspace_access_revoked", the team ID, the workspace ID, the acting user ID, and the timestamp.
6. WHEN workspace permission flags are updated, THE Platform SHALL create an Access_Audit_Log entry recording the action "permissions_updated", the team ID, the workspace ID, the changed fields with previous and new values, the acting user ID, and the timestamp.
7. WHEN an organization member's Org_Role is changed, THE Platform SHALL create an Access_Audit_Log entry recording the action "org_role_changed", the organization ID, the target user ID, the previous role, the new role, the acting user ID, and the timestamp.

### Requirement 12: Access Audit Log API and UI

**User Story:** As an organization admin, I want to view the access audit log through the UI, so that I can review permission changes without querying the database directly.

#### Acceptance Criteria

1. WHEN a GET request is made to `/api/v1/organizations/{orgId}/audit-log` with optional query parameters for filtering by action type, target user, team, workspace, and date range, THE Platform SHALL return a paginated list of Access_Audit_Log entries sorted by timestamp descending.
2. WHEN an Org_Admin navigates to the organization settings page, THE Platform SHALL display an "Audit Log" section or tab showing recent access-related changes.
3. THE Audit Log UI SHALL display for each entry: the action description in human-readable format, the acting user's name, the target entity (user, team, or workspace name), the change details, and the timestamp.
4. THE Audit Log UI SHALL support filtering by action type and searching by user name or team name.
5. IF a non-admin user attempts to access the audit log endpoint, THEN THE Platform SHALL return an HTTP 403 Forbidden response.

### Requirement 13: Team Management Authorization for Team Managers

**User Story:** As a team manager, I want to add and remove members from my team and manage workspace assignments for my team, so that I can manage my team without requiring org admin intervention.

#### Acceptance Criteria

1. WHEN a Team_Manager views the Team_Management_Page, THE Platform SHALL display the detail panel for teams where the user holds the "manager" Team_Member_Role.
2. WHEN a Team_Manager clicks "Add Member" on a team the user manages, THE Platform SHALL display the Member_Picker and allow the Team_Manager to add members to that team.
3. WHEN a Team_Manager clicks "Remove" on a member of a team the user manages, THE Platform SHALL allow the removal after confirmation.
4. IF a Team_Manager attempts to manage a team where the user does not hold the "manager" role, THEN THE Platform SHALL hide the management controls (Add Member, Remove, role dropdown) for that team.
5. WHEN a Team_Manager manages workspace assignments for a team the user manages, THE Platform SHALL allow the Team_Manager to assign workspaces, update permissions, and revoke workspace access for that team.

### Requirement 14: API Client Functions for New Endpoints

**User Story:** As a frontend developer, I want TypeScript API client functions for all new backend endpoints, so that frontend components can call them consistently through the existing API_Client module.

#### Acceptance Criteria

1. THE API_Client SHALL export a function `getAvailableTeamMembers(teamId: string)` that calls GET `/api/v1/teams/{teamId}/available-members` and returns a typed array of eligible members.
2. THE API_Client SHALL export a function `updateTeamMemberRole(teamId: string, userId: string, role: string)` that calls PUT `/api/v1/teams/{teamId}/members/{userId}` with the role payload.
3. THE API_Client SHALL export a function `getUserEffectiveAccess(orgId: string, userId: string)` that calls GET `/api/v1/organizations/{orgId}/members/{userId}/effective-access` and returns a typed effective access summary.
4. THE API_Client SHALL export a function `getMyAccess()` that calls GET `/api/v1/auth/my-access` and returns the current user's team memberships and workspace permissions.
5. THE API_Client SHALL export a function `getAuditLog(orgId: string, params?: AuditLogParams)` that calls GET `/api/v1/organizations/{orgId}/audit-log` with optional filter parameters and returns a paginated list of audit entries.

### Requirement 15: Inline Workspace Permission Editing on Teams Page

**User Story:** As an organization admin, I want to edit workspace permission flags directly from the team detail panel on the Teams page, so that I can adjust granular permissions without navigating to the workspace Access tab.

#### Acceptance Criteria

1. WHEN an Org_Admin views the workspace access list in a team detail panel, THE Team_Management_Page SHALL display each workspace's Access_Level in an editable dropdown and each Permission_Flag as a toggleable checkbox.
2. WHEN the Org_Admin changes an Access_Level or toggles a Permission_Flag, THE Platform SHALL call the PUT `/api/v1/teams/{teamId}/workspaces/{workspaceId}` endpoint with the changed field.
3. WHEN the permission update API call succeeds, THE Team_Management_Page SHALL reflect the updated value immediately without requiring a full page reload.
4. IF the permission update API call fails, THEN THE Platform SHALL revert the changed field to its previous value and display a descriptive error message.

### Requirement 16: Sidebar and Navigation Access Gating

**User Story:** As a platform user, I want the sidebar navigation to show only the pages I am authorized to access based on my organization role, so that I have a clear and uncluttered navigation experience.

#### Acceptance Criteria

1. WHEN a user with the Org_Admin role views the sidebar, THE Platform SHALL display links to: Workspaces, Teams, Users, Settings, and Profile.
2. WHEN a user with the "operator" Org_Role views the sidebar, THE Platform SHALL display links to: Workspaces, Settings, and Profile.
3. WHEN a user with the "viewer" Org_Role views the sidebar, THE Platform SHALL display links to: Workspaces and Profile.
4. WHEN a user with no team-based workspace access and a "viewer" or "operator" Org_Role views the sidebar, THE Platform SHALL display only the Profile link.
5. THE Platform SHALL determine sidebar visibility using the existing `useOrgRole` hook and the user's team membership status.
