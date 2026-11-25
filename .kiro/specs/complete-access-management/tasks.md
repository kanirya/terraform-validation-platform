# Implementation Plan: Complete Access Management

## Overview

This plan implements the remaining IAM features for the Terraform Validation Platform. It starts with the backend domain entity and data layer (AccessAuditLog), then adds new API endpoints (update team member role, available-members, effective-access, my-access, audit-log), wires audit logging into existing controllers, adds frontend API client functions, builds reusable picker components, and finally enhances the TeamManagementPage, UserManagementPage, ProfilePage, and Sidebar. Each task builds incrementally on the previous.

## Tasks

- [x] 1. Create AccessAuditLog entity and EF Core configuration
  - [x] 1.1 Create `AccessAuditLog` domain entity in `src/TerraformValidation.Domain/Entities/AccessAuditLog.cs`
    - Define all properties: Id, OrganizationId, Action, ActorId, TargetUserId, TeamId, WorkspaceId, Details (JSON string), Timestamp
    - Add navigation properties: Organization, Actor (AppUser), TargetUser (AppUser), Team, Workspace
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5, 11.6, 11.7_

  - [x] 1.2 Create EF Core configuration in `src/TerraformValidation.Infrastructure/Persistence/Configurations/AccessAuditLogConfiguration.cs`
    - Map to "AccessAuditLogs" table
    - Configure composite index on (OrganizationId, Timestamp desc), indexes on ActorId and TargetUserId
    - Configure FK relationships with OnDelete NoAction for Actor/TargetUser and SetNull for Team/Workspace
    - _Requirements: 11.1, 12.1_

  - [x] 1.3 Register `DbSet<AccessAuditLog>` in `PlatformDbContext`
    - Add `public DbSet<AccessAuditLog> AccessAuditLogs => Set<AccessAuditLog>();`
    - _Requirements: 11.1_

  - [x] 1.4 Create and apply EF Core migration for AccessAuditLog table
    - Run `dotnet ef migrations add AddAccessAuditLog` and `dotnet ef database update`
    - _Requirements: 11.1_

- [x] 2. Add new backend endpoints to TeamController
  - [x] 2.1 Add PUT `/api/v1/teams/{teamId}/members/{userId}` endpoint to TeamController
    - Validate role is "manager" or "member", return 400 for invalid values
    - Find TeamMember record, return 404 if not found
    - Update Role property and save, return 200 with teamId, userId, role
    - _Requirements: 3.1, 3.2, 3.3, 3.4_

  - [ ]* 2.2 Write property test for team member role validation (Property 3)
    - **Property 3: Team member role validation rejects invalid values**
    - Generate random strings; verify only "manager" and "member" return 200, all others return 400
    - **Validates: Requirements 3.2**

  - [x] 2.3 Add GET `/api/v1/teams/{teamId}/available-members` endpoint to TeamController
    - Get team's org ID, return 404 if team not found
    - Query active org members minus existing team members
    - Return userId, email, fullName, orgRole for each eligible member
    - _Requirements: 4.1, 4.2, 4.3, 4.4_

  - [ ]* 2.4 Write property test for available members set difference (Property 1)
    - **Property 1: Available members equals set difference**
    - Generate random org member lists and team member subsets; verify result = active org members − team members
    - **Validates: Requirements 1.2, 4.1, 4.4, 5.2**

- [x] 3. Add effective-access and my-access backend endpoints
  - [x] 3.1 Add GET `/api/v1/organizations/{orgId}/members/{userId}/effective-access` to OrganizationController
    - Check if user is org admin → return `{ isOrgAdmin: true, workspaces: [] }`
    - Otherwise, find all teams the user belongs to, collect all TeamWorkspaceAccess records
    - Group by workspace, OR-merge boolean flags, pick highest access level, collect contributing team names
    - Return 404 if user not found in org
    - _Requirements: 8.1, 8.2, 8.3, 8.4, 8.5_

  - [ ]* 3.2 Write property test for effective access OR-merge (Property 2)
    - **Property 2: Effective access equals OR-merge of team-workspace access**
    - Generate random TeamWorkspaceAccess records across multiple teams/workspaces; verify OR-merge and highest access level
    - **Validates: Requirements 8.1, 8.2, 8.3, 10.1, 10.3**

  - [x] 3.3 Add GET `/api/v1/auth/my-access` to AuthController
    - Get current user ID from JWT claims
    - Get org ID from OrgId header or first org membership
    - Return isOrgAdmin flag, teams list (teamId, teamName, role), and effective workspace access (reuse same OR-merge logic from 3.1)
    - _Requirements: 10.1, 10.2, 10.3, 10.4_

- [x] 4. Add audit logging to controllers
  - [x] 4.1 Add audit logging to TeamController for member add, member remove, role change, workspace assign, workspace revoke, and permission update actions
    - After each successful mutation, create an AccessAuditLog entry with correct action, actorId, targetUserId, teamId, workspaceId, details JSON, and timestamp
    - Get actorId from JWT claims, get orgId from team's OrganizationId
    - For role changes: include `{ "previousRole": "...", "newRole": "..." }` in details
    - For permission updates: include changed fields with previous/new values in details
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5, 11.6_

  - [x] 4.2 Add audit logging to OrganizationController for org role changes
    - After UpdateMemberRole succeeds, create AccessAuditLog entry with action "org_role_changed", previous and new role in details
    - _Requirements: 11.7_

  - [ ]* 4.3 Write property test for audit log creation (Property 4)
    - **Property 4: Every permission-changing action produces an audit log entry**
    - Generate random valid operations; execute each; verify a matching AccessAuditLog entry exists with correct fields
    - **Validates: Requirements 11.1, 11.2, 11.3, 11.4, 11.5, 11.6, 11.7**

- [x] 5. Add audit log query endpoint
  - [x] 5.1 Add GET `/api/v1/organizations/{orgId}/audit-log` to OrganizationController
    - Require org admin role, return 403 for non-admins
    - Support query params: action, userId, teamId, workspaceId, from, to, page (default 1), pageSize (default 50)
    - Query AccessAuditLogs filtered by orgId and optional params, ordered by Timestamp desc
    - Include actor name, target user name, team name, workspace name via joins
    - Return `{ items, total, page, pageSize }`
    - _Requirements: 12.1, 12.5_

  - [ ]* 5.2 Write property test for audit log pagination (Property 5)
    - **Property 5: Audit log pagination returns correctly sorted pages**
    - Generate random audit entries; query with random page/pageSize; verify sorting, page size, total count, no duplicates
    - **Validates: Requirements 12.1**

- [x] 6. Checkpoint — Backend complete
  - Ensure all tests pass, ask the user if questions arise.

- [x] 7. Add frontend API client functions for new endpoints
  - [x] 7.1 Add new TypeScript types and API functions to `packages/frontend/src/api/client.ts`
    - Add types: `AvailableMember`, `EffectiveWorkspaceAccess`, `EffectiveAccessSummary`, `MyAccessSummary`, `AuditLogEntry`, `AuditLogParams`, `AuditLogResponse`
    - Add functions: `getAvailableTeamMembers(teamId)`, `updateTeamMemberRole(teamId, userId, role)`, `getUserEffectiveAccess(orgId, userId)`, `getMyAccess()`, `getAuditLog(orgId, params?)`
    - _Requirements: 14.1, 14.2, 14.3, 14.4, 14.5_

- [x] 8. Build MemberPicker and TeamPicker components
  - [x] 8.1 Create `MemberPicker` component at `packages/frontend/src/components/common/MemberPicker.tsx` with CSS module
    - Props: `teamId`, `onSelect(userId)`, `onClose()`
    - Fetch available members via `getAvailableTeamMembers(teamId)` on mount
    - Render searchable dropdown with client-side text filtering on name/email
    - Show loading state, empty state ("No eligible members"), and error state with retry
    - _Requirements: 1.2, 4.1_

  - [x] 8.2 Create `TeamPicker` component at `packages/frontend/src/components/common/TeamPicker.tsx` with CSS module
    - Props: `excludeTeamIds`, `orgId`, `onSelect(teamId)`, `onClose()`
    - Fetch all teams via `listTeams(orgId)`, filter out `excludeTeamIds` client-side
    - Render searchable dropdown with client-side text filtering on team name
    - Show empty state ("No available teams") when all teams excluded
    - _Requirements: 5.2, 5.5_

- [x] 9. Overhaul TeamManagementPage with member management and inline permission editing
  - [x] 9.1 Add member management to TeamManagementPage
    - Add "Add Member" button below members list → opens MemberPicker
    - On member select: call `addTeamMember(teamId, userId)`, refresh team detail
    - Add "Remove" button per member row → confirmation → call `removeTeamMember(teamId, userId)`, refresh
    - Add role dropdown per member row (manager/member) → on change call `updateTeamMemberRole(teamId, userId, role)`
    - Implement optimistic update with rollback on failure for role changes
    - Show error toast on API failures
    - _Requirements: 1.1, 1.2, 1.3, 1.4, 1.5, 1.6, 1.7, 2.1, 2.2, 2.3, 2.4_

  - [x] 9.2 Add inline workspace permission editing to TeamManagementPage
    - Replace static permission badges with access level dropdown (read/plan/write/admin) and permission flag checkboxes per workspace row
    - On change: call `updateWorkspaceAccess(teamId, workspaceId, { field: value })`
    - Implement optimistic update with rollback on failure
    - _Requirements: 15.1, 15.2, 15.3, 15.4_

  - [x] 9.3 Add team manager authorization gating to TeamManagementPage
    - Use `useOrgRole` to check if user is org admin
    - For non-admins, check if user is team manager via team detail members list
    - Hide "Add Member", "Remove", role dropdown, and permission editing controls for teams where user is not manager and not org admin
    - _Requirements: 13.1, 13.2, 13.3, 13.4, 13.5_

  - [ ]* 9.4 Write property test for management controls visibility (Property 6)
    - **Property 6: Management controls hidden for non-managers**
    - Generate random team lists with random user roles; verify management controls present only for teams where user is manager or org admin
    - **Validates: Requirements 13.4**

- [x] 10. Enhance UserManagementPage with team management and effective access
  - [x] 10.1 Add "Add to Team" and "Remove from Team" functionality to UserManagementPage
    - Add "Add to Team" button per user row → opens TeamPicker with user's current team IDs excluded
    - On team select: call `addTeamMember(teamId, userId)`, refresh members list
    - Render each team badge with a "×" remove button → confirmation → call `removeTeamMember(teamId, userId)`, refresh
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 6.1, 6.2, 6.3_

  - [x] 10.2 Add expandable effective access summary to UserManagementPage
    - Add expand/collapse toggle per user row
    - On expand: call `getUserEffectiveAccess(orgId, userId)`, show skeleton while loading
    - Display workspace list with name, access level, permission flag badges, contributing team names
    - For org admins: show "Full Access (Org Admin)" badge instead of workspace list
    - For users with no access: show "No workspace access" message
    - _Requirements: 7.1, 7.2, 7.3, 7.4_

- [x] 11. Enhance ProfilePage with access summary
  - [x] 11.1 Add "My Teams" and "My Workspace Access" sections to ProfilePage
    - Call `getMyAccess()` on mount, show skeleton while loading
    - Render "My Teams" section: list each team with name and role badge
    - Render "My Workspace Access" section: list each workspace with name, access level, permission flag badges, contributing team names
    - For org admins: show "Organization Admin — Full Access" badge at top
    - For users with no teams: show "Not assigned to any teams" message
    - _Requirements: 9.1, 9.2, 9.3, 9.4, 9.5_

- [x] 12. Add audit log UI and sidebar navigation gating
  - [x] 12.1 Add audit log section to OrgSettingsPage
    - Add "Audit Log" tab or section visible only to org admins
    - Call `getAuditLog(orgId, params)` with pagination
    - Display entries: human-readable action description, actor name, target entity, change details, timestamp
    - Add filter dropdown for action type and search input for user/team name
    - _Requirements: 12.2, 12.3, 12.4_

  - [x] 12.2 Update Sidebar navigation gating
    - Add "Profile" nav item to `ALL_NAV_ITEMS` with minRole "viewer"
    - Verify existing gating: Teams/Users require admin, Settings requires operator, Workspaces requires viewer
    - For viewers with no team-based workspace access: conditionally hide Workspaces link (requires checking my-access or team membership)
    - _Requirements: 16.1, 16.2, 16.3, 16.4, 16.5_

- [x] 13. Final checkpoint — Ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation
- Property tests validate universal correctness properties from the design document
- Backend tasks (1–6) should be completed before frontend tasks (7–12)
- The existing `PermissionService.GetWorkspaceAccessAsync` OR-merge logic should be reused for effective-access computation
