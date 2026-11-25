# Implementation Plan: Team Workspace Access

## Overview

Implement end-to-end team-based workspace access control: a backend permission resolver with enforcement on API endpoints, a permissions API for the frontend, a `useWorkspacePermissions` hook, an Access tab on the workspace detail page, permission-gated UI rendering, and workspace list filtering by team access. The backend is .NET 8 / C# with EF Core; the frontend is React / TypeScript with React Query.

## Tasks

- [x] 1. Create EffectivePermissionsDto and WorkspacePermissionResolver
  - [x] 1.1 Create `EffectivePermissionsDto` record in `Infrastructure/Auth/`
    - Define record with `AccessLevel`, `CanPlan`, `CanApply`, `CanDestroy`, `CanManageVariables`, `CanManageSettings`, `CanDelete`, and `ContributingTeams` (List<string>)
    - _Requirements: 1.1, 1.2, 1.3, 3.1, 3.3_
  - [x] 1.2 Create `WorkspacePermissionResolver` service in `Infrastructure/Auth/`
    - Wrap existing `PermissionService.GetWorkspaceAccessAsync` to produce `EffectivePermissionsDto`
    - Query contributing team names from `TeamWorkspaceAccess` → `Team.Name` for the matched records
    - For org admins, return full permissions with all flags true and accessLevel "admin"
    - For no-access users, return null
    - Register in DI container
    - _Requirements: 1.1, 1.2, 1.3, 1.4, 1.5, 3.3_
  - [ ]* 1.3 Write property test: Boolean permission flags merge as logical OR (Property 1)
    - **Property 1: Boolean permission flags merge as logical OR**
    - **Validates: Requirements 1.2**
  - [ ]* 1.4 Write property test: Access level resolves to hierarchy maximum (Property 2)
    - **Property 2: Access level resolves to hierarchy maximum**
    - **Validates: Requirements 1.3**
  - [ ]* 1.5 Write property test: Organization admin receives full permissions (Property 3)
    - **Property 3: Organization admin receives full permissions**
    - **Validates: Requirements 1.5**
  - [ ]* 1.6 Write property test: Resolver considers exactly the correct records and reports contributing teams (Property 4)
    - **Property 4: Resolver considers exactly the correct records and reports contributing teams**
    - **Validates: Requirements 1.1, 3.3**

- [x] 2. Create WorkspacePermissionAttribute action filter and enforce permissions on endpoints
  - [x] 2.1 Create `WorkspacePermissionAttribute` as an `IAsyncActionFilter` in `Infrastructure/Auth/`
    - Extract `workspaceId` (or `id`) from route values
    - Extract `userId` from JWT claims
    - Call `WorkspacePermissionResolver.ResolveAsync`; return 403 with descriptive error if permission denied
    - Support a `requiredPermission` string parameter (e.g., "plan", "apply", "destroy", "variables", "settings", "delete", "read")
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6_
  - [x] 2.2 Apply `[WorkspacePermission("plan")]` to `WorkspacesController.TriggerRun` and replace `OperatorOrAdmin` policy
    - _Requirements: 2.1_
  - [x] 2.3 Apply `[WorkspacePermission("apply")]` to `RunsController` apply endpoint
    - _Requirements: 2.2_
  - [x] 2.4 Apply `[WorkspacePermission("destroy")]` to `RunsController` destroy endpoint
    - _Requirements: 2.3_
  - [x] 2.5 Apply `[WorkspacePermission("variables")]` to variable CRUD endpoints on `WorkspacesController` or relevant controller
    - _Requirements: 2.4_
  - [x] 2.6 Apply `[WorkspacePermission("settings")]` to `WorkspacesController.Update` and `[WorkspacePermission("delete")]` to `WorkspacesController.Delete`
    - _Requirements: 2.5_
  - [ ]* 2.7 Write unit tests for WorkspacePermissionAttribute
    - Test 403 returned when user lacks required permission
    - Test pass-through when user has required permission
    - Test org admin bypass
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6_

- [x] 3. Checkpoint
  - Ensure all tests pass, ask the user if questions arise.

- [x] 4. Add workspace permissions API endpoint and filter workspace listing
  - [x] 4.1 Add `GET /api/v1/workspaces/{id}/permissions` endpoint to `WorkspacesController`
    - Call `WorkspacePermissionResolver.ResolveAsync` and return `EffectivePermissionsDto`
    - Return 403 if resolver returns null (no access)
    - _Requirements: 3.1, 3.2, 3.3_
  - [x] 4.2 Filter workspace list endpoint for non-admin users
    - Join through `TeamMember` → `TeamWorkspaceAccess` to return only accessible workspaces
    - Org admins see all workspaces (existing behavior)
    - Ensure no duplicate workspaces when user has multiple team paths
    - _Requirements: 2.7, 6.1, 6.2, 6.3_
  - [ ]* 4.3 Write property test: Workspace list contains exactly accessible workspaces for non-admin users (Property 5)
    - **Property 5: Workspace list contains exactly accessible workspaces for non-admin users**
    - **Validates: Requirements 2.7, 6.1, 6.3**
  - [ ]* 4.4 Write property test: Organization admin workspace list is complete (Property 6)
    - **Property 6: Organization admin workspace list is complete**
    - **Validates: Requirements 6.2**

- [x] 5. Add available-teams and available-workspaces helper endpoints
  - [x] 5.1 Add `GET /api/v1/workspaces/{id}/available-teams` to `WorkspacesController` or `TeamController`
    - Return org teams not yet assigned to the workspace
    - _Requirements: 4.3_
  - [x] 5.2 Add `GET /api/v1/teams/{teamId}/available-workspaces` to `TeamController`
    - Return org workspaces not yet assigned to the team
    - _Requirements: 9.2_

- [x] 6. Checkpoint
  - Ensure all tests pass, ask the user if questions arise.

- [x] 7. Create frontend API client functions and useWorkspacePermissions hook
  - [x] 7.1 Add API client functions in `packages/frontend/src/api/client.ts`
    - `getWorkspacePermissions(workspaceId)` → `GET /api/v1/workspaces/{id}/permissions`
    - `updateWorkspaceAccess(teamId, workspaceId, req)` → `PUT /api/v1/teams/{teamId}/workspaces/{workspaceId}`
    - `revokeWorkspaceAccess(teamId, workspaceId)` → `DELETE /api/v1/teams/{teamId}/workspaces/{workspaceId}`
    - `getAvailableTeamsForWorkspace(workspaceId)` → `GET /api/v1/workspaces/{id}/available-teams`
    - `getAvailableWorkspacesForTeam(teamId)` → `GET /api/v1/teams/{teamId}/available-workspaces`
    - Define `EffectivePermissions` TypeScript interface
    - _Requirements: 3.1, 7.1_
  - [x] 7.2 Create `useWorkspacePermissions(workspaceId)` hook in `packages/frontend/src/hooks/`
    - Fetch from `getWorkspacePermissions`, cache with React Query (`staleTime: 5min`)
    - Return `{ permissions, isLoading, isError }`
    - On 403 response, return empty permission set (all flags false, accessLevel "none")
    - _Requirements: 7.1, 7.2, 7.3, 7.4_
  - [ ]* 7.3 Write unit tests for useWorkspacePermissions hook
    - Test loading state, success state, and 403 fallback
    - _Requirements: 7.3, 7.4_

- [x] 8. Build Access tab component for WorkspaceDetailPage
  - [x] 8.1 Create `AccessTab` component in `packages/frontend/src/pages/` or `components/workspace/`
    - Display list of teams assigned to the workspace with accessLevel and permission badges
    - "Add Team" button opens a dropdown of available teams (from `getAvailableTeamsForWorkspace`)
    - Inline permission editing (access level dropdown + toggle switches for boolean flags)
    - Remove team button calls `revokeWorkspaceAccess`
    - Optimistic updates with rollback on error
    - _Requirements: 4.2, 4.3, 4.4, 4.5, 4.6, 8.1, 8.2, 8.3_
  - [x] 8.2 Create `AccessTab.module.css` for styling
    - Follow existing Framer dark theme patterns
    - _Requirements: 4.2_

- [x] 9. Integrate permission-gated rendering into WorkspaceDetailPage
  - [x] 9.1 Update `WorkspaceDetailPage` to use `useWorkspacePermissions` instead of `useOrgRole` for tab/button visibility
    - Show Overview, Runs, State tabs for all users with access
    - Show Variables tab only if `canManageVariables`
    - Show Settings tab only if `canManageSettings`
    - Show Access tab only if user is org admin
    - Show "Trigger Run" button only if `canPlan`
    - _Requirements: 4.1, 4.7, 5.1, 5.2, 5.3, 5.4_
  - [x] 9.2 Update run detail page to hide "Confirm & Apply" if user lacks `canApply`
    - _Requirements: 5.5_
  - [x] 9.3 Update Settings tab to hide "Destroy Resources" button if user lacks `canDestroy`
    - _Requirements: 5.6_
  - [ ]* 9.4 Write property test: UI element visibility matches permission flags (Property 7)
    - **Property 7: UI element visibility matches permission flags**
    - **Validates: Requirements 5.1, 5.2, 5.3, 5.4, 5.5, 5.6**

- [x] 10. Checkpoint
  - Ensure all tests pass, ask the user if questions arise.

- [x] 11. Add workspace access summary to TeamManagementPage
  - [x] 11.1 Add "Assign Workspace" button to team detail view on `TeamManagementPage`
    - Show workspace picker dropdown (from `getAvailableWorkspacesForTeam`)
    - Call `assignTeamWorkspace` on selection with default permissions
    - _Requirements: 9.1, 9.2_
  - [x] 11.2 Add remove workspace assignment action to team detail view
    - Call `revokeWorkspaceAccess` and update displayed list
    - _Requirements: 9.3_

- [x] 12. Wire partial update logic for team-workspace access permissions
  - [x] 12.1 Verify `TeamController.UpdateWorkspaceAccess` only updates provided fields (existing implementation)
    - Confirm the existing `UpdateWorkspaceAccessRequest` with nullable fields preserves unchanged flags
    - Add any missing validation (e.g., reject invalid accessLevel values)
    - _Requirements: 8.1, 8.2_
  - [ ]* 12.2 Write property test: Partial flag update preserves unchanged flags (Property 8)
    - **Property 8: Partial flag update preserves unchanged flags**
    - **Validates: Requirements 8.2**

- [x] 13. Final checkpoint
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation
- Property tests validate universal correctness properties from the design document
- The backend already has `PermissionService` with OR-merge logic; `WorkspacePermissionResolver` wraps it to produce a typed DTO
- Existing `TeamController` endpoints for assign/update/revoke workspace access are already implemented; tasks focus on the new resolver, enforcement filter, permissions API, and frontend integration
