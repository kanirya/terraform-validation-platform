# Design Document: Team Workspace Access

## Overview

This feature implements end-to-end team-based workspace access control for the Terraform Cloud-like platform. It connects the existing `Team`, `TeamMember`, and `TeamWorkspaceAccess` entities to a permission resolution layer that computes effective user permissions per workspace, enforces those permissions on backend API endpoints, and drives permission-aware rendering in the React frontend.

The system follows a most-permissive (OR) merge strategy: when a user belongs to multiple teams with access to the same workspace, each boolean permission flag is OR'd across all team assignments, and the highest `accessLevel` wins. Organization admins bypass all checks with full access.

Key deliverables:
- `WorkspacePermissionResolver` service in the backend that computes effective permissions
- Permission enforcement middleware/filters on workspace-scoped API endpoints
- `GET /api/v1/workspaces/{id}/permissions` endpoint for the frontend
- `useWorkspacePermissions(workspaceId)` React hook with React Query caching
- "Access" tab on `WorkspaceDetailPage` for managing team-workspace assignments (admin-only)
- Permission-gated tab/button rendering throughout the workspace UI
- Workspace listing filtered by team access for non-admin users

## Architecture

```mermaid
graph TD
    subgraph Frontend
        WDP[WorkspaceDetailPage]
        UWP[useWorkspacePermissions hook]
        AT[Access Tab]
        PG[Permission-gated UI]
        TMP[TeamManagementPage]
    end

    subgraph Backend API
        WC[WorkspacesController]
        TC[TeamController]
        RC[RunsController]
        PAF[PermissionAuthorizationFilter]
    end

    subgraph Infrastructure
        WPR[WorkspacePermissionResolver]
        PS[PermissionService]
        DB[(PostgreSQL)]
    end

    WDP --> UWP
    UWP -->|GET /workspaces/{id}/permissions| WC
    AT -->|POST/PUT/DELETE team assignments| TC
    PG --> UWP

    WC --> PAF
    RC --> PAF
    PAF --> WPR
    WPR --> PS
    PS --> DB

    TMP -->|GET /teams/{id}| TC
    TC --> DB
```

The architecture layers:

1. **Permission Resolution Layer** — `WorkspacePermissionResolver` extends the existing `PermissionService` to expose a structured `EffectivePermissions` DTO. It queries `TeamWorkspaceAccess` records via `TeamMember` joins and merges them using OR logic.

2. **Enforcement Layer** — A reusable `WorkspacePermissionAttribute` (action filter) decorates controller actions. It extracts the workspace ID from the route, calls the resolver, and returns 403 if the required permission is missing. This replaces the current broad `OperatorOrAdmin` policy checks with granular workspace-level checks.

3. **Permissions API** — A new endpoint on `WorkspacesController` returns the caller's `EffectivePermissions` for a workspace, including contributing team names.

4. **Frontend Permission Layer** — `useWorkspacePermissions(workspaceId)` fetches and caches permissions via React Query. Components use the returned flags to conditionally render tabs, buttons, and actions.

5. **Access Management UI** — The Access tab on `WorkspaceDetailPage` (admin-only) lists assigned teams, supports adding/removing teams, and editing granular permissions inline. The `TeamManagementPage` detail view already shows workspace assignments and will gain an "Assign Workspace" action.

### Design Decisions

- **Action filter over middleware**: Workspace permission checks are implemented as an `[WorkspacePermission("plan")]` attribute on controller actions rather than global middleware. This keeps the check co-located with the endpoint, avoids parsing route parameters in middleware, and allows endpoints that don't need workspace-level checks (e.g., org-level endpoints) to remain unaffected.

- **Reuse PermissionService**: The existing `PermissionService.GetWorkspaceAccessAsync` already implements the OR-merge logic. `WorkspacePermissionResolver` wraps it to produce a typed DTO and attach contributing team names, avoiding duplication.

- **Frontend caching strategy**: Permissions are cached per workspace ID with a 5-minute stale time. Mutations on the Access tab invalidate the cache for the affected workspace so the UI reflects changes immediately.

- **Workspace list filtering**: For non-admin users, the workspace list endpoint will join through `TeamMember` → `TeamWorkspaceAccess` to return only accessible workspaces. This is done at the query level in the controller to avoid loading all workspaces and filtering in memory.

## Components and Interfaces

### Backend Components

#### 1. EffectivePermissionsDto
```csharp
public record EffectivePermissionsDto(
    string AccessLevel,
    bool CanPlan,
    bool CanApply,
    bool CanDestroy,
    bool CanManageVariables,
    bool CanManageSettings,
    bool CanDelete,
    List<string> ContributingTeams
);
```

#### 2. WorkspacePermissionResolver
```csharp
public class WorkspacePermissionResolver
{
    Task<EffectivePermissionsDto?> ResolveAsync(Guid userId, Guid workspaceId, CancellationToken ct);
}
```
Wraps `PermissionService.GetWorkspaceAccessAsync` and enriches the result with contributing team names.

#### 3. WorkspacePermissionAttribute (Action Filter)
```csharp
[AttributeUsage(AttributeTargets.Method)]
public class WorkspacePermissionAttribute : Attribute, IAsyncActionFilter
{
    public WorkspacePermissionAttribute(string requiredPermission) { }
    // Extracts workspaceId from route, resolves permissions, returns 403 if denied
}
```

#### 4. WorkspacesController additions
- `GET /api/v1/workspaces/{id}/permissions` — returns `EffectivePermissionsDto`
- `GET /api/v1/workspaces` — filtered by team access for non-admin users

#### 5. TeamController additions
- `GET /api/v1/teams/{teamId}/available-workspaces` — returns org workspaces not yet assigned to the team
- `GET /api/v1/workspaces/{id}/available-teams` — returns org teams not yet assigned to the workspace

### Frontend Components

#### 1. useWorkspacePermissions hook
```typescript
function useWorkspacePermissions(workspaceId: string): {
  permissions: EffectivePermissions | null;
  isLoading: boolean;
  isError: boolean;
}
```
Fetches `GET /api/v1/workspaces/{id}/permissions`, caches with React Query (`staleTime: 5min`). Returns empty permission set on 403.

#### 2. AccessTab component
```typescript
const AccessTab: React.FC<{ workspaceId: string; orgId: string }>;
```
Displays assigned teams with permission badges. Provides "Add Team" dropdown (filtered to unassigned teams), inline permission editing, and remove actions. Admin-only.

#### 3. PermissionGate component
```typescript
const PermissionGate: React.FC<{
  workspaceId: string;
  permission: keyof EffectivePermissions;
  children: React.ReactNode;
  fallback?: React.ReactNode;
}>;
```
Renders children only if the user has the specified permission on the workspace.

### API Client additions
```typescript
function getWorkspacePermissions(workspaceId: string): Promise<EffectivePermissions>;
function updateWorkspaceAccess(teamId: string, workspaceId: string, req: UpdateAccessRequest): Promise<WorkspaceAccessDto>;
function revokeWorkspaceAccess(teamId: string, workspaceId: string): Promise<void>;
function getAvailableTeamsForWorkspace(workspaceId: string): Promise<TeamDto[]>;
function getAvailableWorkspacesForTeam(teamId: string): Promise<WorkspaceDto[]>;
```

## Data Models

### Existing Entities (no schema changes needed)

The feature builds entirely on existing entities:

#### TeamWorkspaceAccess
| Field | Type | Description |
|-------|------|-------------|
| Id | Guid | Primary key |
| TeamId | Guid | FK → Team |
| WorkspaceId | Guid | FK → WorkspaceEntity |
| AccessLevel | string | "admin" / "write" / "plan" / "read" |
| CanPlan | bool | Can trigger runs |
| CanApply | bool | Can apply plans |
| CanDestroy | bool | Can destroy resources |
| CanManageVariables | bool | Can CRUD workspace variables |
| CanManageSettings | bool | Can modify workspace settings |
| CanDelete | bool | Can delete the workspace |
| CreatedAt | DateTime | Record creation timestamp |

#### TeamMember
| Field | Type | Description |
|-------|------|-------------|
| Id | Guid | Primary key |
| TeamId | Guid | FK → Team |
| UserId | Guid | FK → AppUser |
| Role | string | "manager" / "member" |
| JoinedAt | DateTime | Join timestamp |

#### Access Level Hierarchy
```
admin > write > plan > read
```

### New DTOs

#### EffectivePermissionsDto (Backend → Frontend)
```json
{
  "accessLevel": "write",
  "canPlan": true,
  "canApply": true,
  "canDestroy": false,
  "canManageVariables": true,
  "canManageSettings": false,
  "canDelete": false,
  "contributingTeams": ["Platform Engineering", "DevOps"]
}
```

### Permission Merge Logic

Given a user in teams A and B, both with access to workspace W:

| | Team A | Team B | Effective |
|---|--------|--------|-----------|
| accessLevel | "plan" | "write" | "write" |
| canPlan | true | true | true |
| canApply | false | true | true |
| canDestroy | false | false | false |
| canManageVariables | true | false | true |

The merge is: `effective.flag = teamA.flag OR teamB.flag` for each boolean, and `effective.accessLevel = max(teamA.accessLevel, teamB.accessLevel)`.


## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Boolean permission flags merge as logical OR

*For any* set of `TeamWorkspaceAccess` records for the same workspace, the effective value of each boolean permission flag (`canPlan`, `canApply`, `canDestroy`, `canManageVariables`, `canManageSettings`, `canDelete`) SHALL equal the logical OR of that flag across all records.

**Validates: Requirements 1.2**

### Property 2: Access level resolves to hierarchy maximum

*For any* set of `TeamWorkspaceAccess` records with access levels drawn from `{admin, write, plan, read}`, the effective `accessLevel` SHALL equal the maximum according to the hierarchy `admin > write > plan > read`.

**Validates: Requirements 1.3**

### Property 3: Organization admin receives full permissions

*For any* user who holds the Organization Admin role and *for any* workspace within that organization, the resolved `EffectivePermissions` SHALL have `accessLevel = "admin"` and all boolean permission flags set to `true`, regardless of team assignments.

**Validates: Requirements 1.5**

### Property 4: Resolver considers exactly the correct records and reports contributing teams

*For any* user with a set of team memberships and *for any* workspace, the resolver SHALL consider only `TeamWorkspaceAccess` records where the team contains the user as a member AND the workspace matches. The `contributingTeams` list SHALL contain exactly the names of those teams.

**Validates: Requirements 1.1, 3.3**

### Property 5: Workspace list contains exactly accessible workspaces for non-admin users

*For any* non-admin user with a set of team memberships, the workspace list endpoint SHALL return exactly the set of workspaces where at least one of the user's teams has a `TeamWorkspaceAccess` record, with no duplicates.

**Validates: Requirements 2.7, 6.1, 6.3**

### Property 6: Organization admin workspace list is complete

*For any* Organization Admin user, the workspace list endpoint SHALL return all workspaces in the organization.

**Validates: Requirements 6.2**

### Property 7: UI element visibility matches permission flags

*For any* `EffectivePermissions` object, the Variables tab SHALL be visible if and only if `canManageVariables` is true, the Settings tab SHALL be visible if and only if `canManageSettings` is true, the Trigger Run button SHALL be visible if and only if `canPlan` is true, the Confirm & Apply action SHALL be visible if and only if `canApply` is true, and the Destroy Resources button SHALL be visible if and only if `canDestroy` is true.

**Validates: Requirements 5.1, 5.2, 5.3, 5.4, 5.5, 5.6**

### Property 8: Partial flag update preserves unchanged flags

*For any* existing `TeamWorkspaceAccess` record and *for any* subset of permission flags being updated, the flags not included in the update request SHALL retain their original values.

**Validates: Requirements 8.2**

## Error Handling

### Backend Errors

| Scenario | HTTP Status | Error Code | Message |
|----------|-------------|------------|---------|
| User has no access to workspace | 403 | `FORBIDDEN` | "You do not have permission to perform this action on this workspace" |
| User has no access (permissions endpoint) | 403 | `FORBIDDEN` | "You do not have access to this workspace" |
| Workspace not found | 404 | `NOT_FOUND` | "Workspace not found" |
| Team already assigned to workspace | 400 | `DUPLICATE_ASSIGNMENT` | "This team is already assigned to this workspace" |
| Invalid access level value | 400 | `INVALID_ACCESS_LEVEL` | "Access level must be one of: admin, write, plan, read" |
| Team-workspace assignment not found | 404 | `NOT_FOUND` | "Team-workspace assignment not found" |

### Frontend Error Handling

- **403 on permissions fetch**: `useWorkspacePermissions` returns an empty permission set (`all flags false, accessLevel = "none"`). The UI renders in read-only mode showing only Overview, Runs, and State tabs.
- **Network errors**: React Query retry logic (3 retries with exponential backoff). Toast notification on persistent failure.
- **Stale permissions**: If a mutation succeeds but the permissions cache is stale, the cache is invalidated immediately via `queryClient.invalidateQueries(['workspace-permissions', workspaceId])`.
- **Optimistic updates on Access tab**: Permission changes are applied optimistically in the UI. On failure, the previous state is restored and an error toast is shown.

## Testing Strategy

### Property-Based Tests (Backend — C# with FsCheck or similar)

Property-based tests target the pure permission resolution logic in `WorkspacePermissionResolver` and `PermissionService`:

- **Properties 1–4**: Test the merge logic and resolver behavior with generated sets of `TeamWorkspaceAccess` records, team memberships, and user roles.
- **Property 8**: Test partial update logic with generated initial states and update requests.
- Minimum 100 iterations per property test.
- Tag format: `Feature: team-workspace-access, Property {N}: {title}`

### Property-Based Tests (Frontend — fast-check)

- **Property 7**: Test UI element visibility by generating random `EffectivePermissions` objects and verifying the correct tabs/buttons are rendered.
- Minimum 100 iterations per property test.

### Unit Tests (Example-Based)

- Resolver returns null/empty when no access records exist (Req 1.4)
- Permissions endpoint returns correct DTO shape (Req 3.1)
- 403 response when user has no access to permissions endpoint (Req 3.2)
- Access tab visible for admin, hidden for non-admin (Req 4.1, 4.7)
- Access tab displays assigned teams with correct badges (Req 4.2)
- Add Team dropdown filters to unassigned teams (Req 4.3)
- API calls triggered on assign/update/remove actions (Req 4.4, 4.5, 4.6)
- `useWorkspacePermissions` hook returns loading state (Req 7.3)
- `useWorkspacePermissions` hook returns empty permissions on 403 (Req 7.4)
- Access tab reflects updates without page reload (Req 8.3)
- Team detail view shows workspace assignments (Req 9.1)
- Assign Workspace picker shows unassigned workspaces (Req 9.2)
- Remove workspace assignment updates UI (Req 9.3)

### Integration Tests

- Trigger run endpoint returns 403 without canPlan (Req 2.1)
- Apply endpoint returns 403 without canApply (Req 2.2)
- Destroy endpoint returns 403 without canDestroy (Req 2.3)
- Variables endpoints return 403 without canManageVariables (Req 2.4)
- Settings/delete endpoints return 403 without canManageSettings/canDelete (Req 2.5)
- 403 response includes descriptive error message (Req 2.6)
- Update workspace access endpoint persists accessLevel change (Req 8.1)

### Smoke Tests

- `useWorkspacePermissions` hook can be instantiated and returns expected shape (Req 7.1)
- React Query caching works for permissions (Req 7.2)
