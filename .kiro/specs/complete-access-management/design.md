# Design Document: Complete Access Management

## Overview

This design covers the remaining work to deliver a complete IAM experience for the Terraform Validation Platform. The existing backend already provides team CRUD, team member add/remove, team-workspace assignment with granular permissions, workspace permission resolution via OR-merge, and org member management. The existing frontend has an AccessTab for workspace-level team assignment and permission editing, a TeamManagementPage with team list/detail/workspace assignment, and a UserManagementPage with org member CRUD.

This design focuses exclusively on what's new:

**Backend additions:**
- `PUT /api/v1/teams/{teamId}/members/{userId}` — update team member role
- `GET /api/v1/teams/{teamId}/available-members` — list eligible members for a team
- `GET /api/v1/organizations/{orgId}/members/{userId}/effective-access` — user's full access summary
- `GET /api/v1/auth/my-access` — current user's own access summary
- `AccessAuditLog` entity + audit logging in TeamController and OrganizationController
- `GET /api/v1/organizations/{orgId}/audit-log` — paginated audit log query

**Frontend additions:**
- MemberPicker component (searchable dropdown for adding team members)
- TeamPicker component (searchable dropdown for adding user to team)
- TeamManagementPage overhaul: add/remove members, role dropdown, inline permission editing
- UserManagementPage enhancements: add-to-team, remove-from-team, effective access summary
- ProfilePage access summary (my teams, my workspace access)
- Sidebar navigation gating based on org role
- API client functions for all new endpoints

## Architecture

The system follows the existing Clean Architecture pattern:

```mermaid
graph TD
    subgraph Frontend["React Frontend"]
        MP[MemberPicker]
        TP[TeamPicker]
        TMP[TeamManagementPage]
        UMP[UserManagementPage]
        PP[ProfilePage]
        SB[Sidebar]
        AC[API Client]
    end

    subgraph API["ASP.NET API Layer"]
        TC[TeamController]
        OC[OrganizationController]
        AUC[AuthController]
    end

    subgraph Infrastructure["Infrastructure"]
        PS[PermissionService]
        WPR[WorkspacePermissionResolver]
        DB[(PostgreSQL)]
    end

    subgraph Domain["Domain Entities"]
        TM[TeamMember]
        TWA[TeamWorkspaceAccess]
        AAL[AccessAuditLog]
    end

    TMP --> AC
    UMP --> AC
    PP --> AC
    AC --> TC
    AC --> OC
    AC --> AUC
    TC --> PS
    TC --> DB
    OC --> PS
    OC --> DB
    AUC --> PS
    AUC --> DB
    TC --> AAL
    OC --> AAL
```

**Key design decisions:**
1. Audit logging is inline in controllers (not middleware/events) — keeps it simple, explicit, and consistent with the existing controller-direct-to-DB pattern.
2. Effective access computation reuses the existing `PermissionService.GetWorkspaceAccessAsync` OR-merge logic rather than duplicating it.
3. Frontend picker components (MemberPicker, TeamPicker) are generic searchable dropdowns that receive data via props, keeping them reusable.
4. Sidebar gating uses the existing `useOrgRole` hook — no new auth infrastructure needed.

## Components and Interfaces

### Backend: New Endpoints

#### 1. PUT `/api/v1/teams/{teamId}/members/{userId}` (TeamController)

Updates a team member's role.

```csharp
// Request
record UpdateTeamMemberRoleRequest(string Role);

// Response 200
{ "teamId": "guid", "userId": "guid", "role": "manager" }

// Response 400 — invalid role
{ "error": { "code": "INVALID_ROLE", "message": "Role must be 'manager' or 'member'" } }

// Response 404 — member not found
```

#### 2. GET `/api/v1/teams/{teamId}/available-members` (TeamController)

Returns org members not already in the team.

```csharp
// Response 200
[
  { "userId": "guid", "email": "user@co.com", "fullName": "Jane Doe", "orgRole": "operator" }
]

// Response 404 — team not found
```

#### 3. GET `/api/v1/organizations/{orgId}/members/{userId}/effective-access` (OrganizationController)

Returns a user's effective workspace permissions across all team memberships.

```csharp
// Response 200
{
  "isOrgAdmin": false,
  "workspaces": [
    {
      "workspaceId": "guid",
      "workspaceName": "production",
      "accessLevel": "write",
      "canPlan": true,
      "canApply": true,
      "canDestroy": false,
      "canManageVariables": true,
      "canManageSettings": false,
      "canDelete": false,
      "contributingTeams": ["Platform Team", "DevOps"]
    }
  ]
}

// For org admins:
{ "isOrgAdmin": true, "workspaces": [] }
```

#### 4. GET `/api/v1/auth/my-access` (AuthController)

Returns the current user's teams and effective workspace access.

```csharp
// Response 200
{
  "isOrgAdmin": true,
  "teams": [
    { "teamId": "guid", "teamName": "Platform Team", "role": "manager" }
  ],
  "workspaces": [
    {
      "workspaceId": "guid",
      "workspaceName": "production",
      "accessLevel": "admin",
      "canPlan": true,
      "canApply": true,
      "canDestroy": true,
      "canManageVariables": true,
      "canManageSettings": true,
      "canDelete": true,
      "contributingTeams": ["Platform Team"]
    }
  ]
}
```

#### 5. GET `/api/v1/organizations/{orgId}/audit-log` (OrganizationController)

Returns paginated audit log entries.

```csharp
// Query params: ?action=member_added&userId=guid&teamId=guid&workspaceId=guid&from=date&to=date&page=1&pageSize=50

// Response 200
{
  "items": [
    {
      "id": "guid",
      "action": "member_added",
      "actorId": "guid",
      "actorName": "Admin User",
      "targetUserId": "guid",
      "targetUserName": "Jane Doe",
      "teamId": "guid",
      "teamName": "Platform Team",
      "workspaceId": null,
      "workspaceName": null,
      "details": "{}",
      "timestamp": "2024-01-15T10:30:00Z"
    }
  ],
  "total": 142,
  "page": 1,
  "pageSize": 50
}
```

### Backend: New Entity

#### AccessAuditLog

```csharp
public class AccessAuditLog
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Action { get; set; } = null!;
    // Actions: "member_added", "member_removed", "role_changed",
    //          "workspace_access_granted", "workspace_access_revoked",
    //          "permissions_updated", "org_role_changed"
    public Guid ActorId { get; set; }
    public Guid? TargetUserId { get; set; }
    public Guid? TeamId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public string? Details { get; set; } // JSON: { "previousRole": "member", "newRole": "manager" }
    public DateTime Timestamp { get; set; }

    // Navigation
    public Organization Organization { get; set; } = null!;
    public AppUser Actor { get; set; } = null!;
    public AppUser? TargetUser { get; set; }
    public Team? Team { get; set; }
    public WorkspaceEntity? Workspace { get; set; }
}
```

### Frontend: New Components

#### MemberPicker

A searchable dropdown that displays eligible org members for a team. Receives `teamId` as prop, fetches available members via `getAvailableTeamMembers(teamId)`, filters client-side by search text, and calls `onSelect(userId)` when a member is picked.

```typescript
interface MemberPickerProps {
  teamId: string;
  onSelect: (userId: string) => void;
  onClose: () => void;
}
```

#### TeamPicker

A searchable dropdown that displays teams a user is not already in. Receives the user's current team IDs and the full team list, filters client-side, and calls `onSelect(teamId)` when a team is picked.

```typescript
interface TeamPickerProps {
  excludeTeamIds: string[];
  orgId: string;
  onSelect: (teamId: string) => void;
  onClose: () => void;
}
```

### Frontend: Page Enhancements

#### TeamManagementPage Changes
- Add "Add Member" button → opens MemberPicker
- Add "Remove" button per member row → confirmation → DELETE call
- Add role dropdown per member row → PUT call on change
- Add inline permission editing per workspace row (access level dropdown + permission flag checkboxes) → PUT call on change

#### UserManagementPage Changes
- Add "Add to Team" button per user row → opens TeamPicker
- Add "Remove" (×) button per team badge → confirmation → DELETE call
- Add expandable effective access summary per user row

#### ProfilePage Changes
- Add "My Teams" section listing team memberships with roles
- Add "My Workspace Access" section showing effective access summary
- Add "Organization Admin — Full Access" badge for org admins

#### Sidebar Changes
- Gate "Teams" and "Users" links behind `isAdmin` from `useOrgRole`
- Gate "Settings" behind `isOperator`
- Always show "Workspaces" and "Profile"
- Hide "Workspaces" if viewer with no team access

### Frontend: API Client Additions

```typescript
// New functions in api/client.ts
export function getAvailableTeamMembers(teamId: string): Promise<AvailableMember[]>;
export function updateTeamMemberRole(teamId: string, userId: string, role: string): Promise<any>;
export function getUserEffectiveAccess(orgId: string, userId: string): Promise<EffectiveAccessSummary>;
export function getMyAccess(): Promise<MyAccessSummary>;
export function getAuditLog(orgId: string, params?: AuditLogParams): Promise<AuditLogResponse>;

// New types
export interface AvailableMember {
  userId: string;
  email: string;
  fullName: string;
  orgRole: string;
}

export interface EffectiveWorkspaceAccess {
  workspaceId: string;
  workspaceName: string;
  accessLevel: string;
  canPlan: boolean;
  canApply: boolean;
  canDestroy: boolean;
  canManageVariables: boolean;
  canManageSettings: boolean;
  canDelete: boolean;
  contributingTeams: string[];
}

export interface EffectiveAccessSummary {
  isOrgAdmin: boolean;
  workspaces: EffectiveWorkspaceAccess[];
}

export interface MyAccessSummary {
  isOrgAdmin: boolean;
  teams: { teamId: string; teamName: string; role: string }[];
  workspaces: EffectiveWorkspaceAccess[];
}

export interface AuditLogEntry {
  id: string;
  action: string;
  actorId: string;
  actorName: string;
  targetUserId?: string;
  targetUserName?: string;
  teamId?: string;
  teamName?: string;
  workspaceId?: string;
  workspaceName?: string;
  details?: string;
  timestamp: string;
}

export interface AuditLogParams {
  action?: string;
  userId?: string;
  teamId?: string;
  workspaceId?: string;
  from?: string;
  to?: string;
  page?: number;
  pageSize?: number;
}

export interface AuditLogResponse {
  items: AuditLogEntry[];
  total: number;
  page: number;
  pageSize: number;
}
```

## Data Models

### New Entity: AccessAuditLog

| Column | Type | Constraints | Description |
|--------|------|-------------|-------------|
| Id | Guid | PK | Unique identifier |
| OrganizationId | Guid | FK → Organizations, NOT NULL | Scoping to org |
| Action | string | NOT NULL | Action type enum string |
| ActorId | Guid | FK → Users, NOT NULL | User who performed the action |
| TargetUserId | Guid? | FK → Users, nullable | User affected by the action |
| TeamId | Guid? | FK → Teams, nullable | Team involved |
| WorkspaceId | Guid? | FK → Workspaces, nullable | Workspace involved |
| Details | string? | nullable, JSON | Change details (previous/new values) |
| Timestamp | DateTime | NOT NULL | When the action occurred |

**Indexes:**
- `IX_AccessAuditLog_OrganizationId_Timestamp` (composite, descending on Timestamp) — primary query path
- `IX_AccessAuditLog_ActorId` — filter by who made the change
- `IX_AccessAuditLog_TargetUserId` — filter by affected user

### EF Core Configuration

```csharp
public class AccessAuditLogConfiguration : IEntityTypeConfiguration<AccessAuditLog>
{
    public void Configure(EntityTypeBuilder<AccessAuditLog> builder)
    {
        builder.ToTable("AccessAuditLogs");
        builder.HasKey(e => e.Id);
        builder.HasIndex(e => new { e.OrganizationId, e.Timestamp }).IsDescending(false, true);
        builder.HasIndex(e => e.ActorId);
        builder.HasIndex(e => e.TargetUserId);
        builder.HasOne(e => e.Organization).WithMany().HasForeignKey(e => e.OrganizationId);
        builder.HasOne(e => e.Actor).WithMany().HasForeignKey(e => e.ActorId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(e => e.TargetUser).WithMany().HasForeignKey(e => e.TargetUserId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(e => e.Team).WithMany().HasForeignKey(e => e.TeamId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(e => e.Workspace).WithMany().HasForeignKey(e => e.WorkspaceId).OnDelete(DeleteBehavior.SetNull);
    }
}
```

### Existing Entities (unchanged)

- **TeamMember**: `{ Id, TeamId, UserId, Role, JoinedAt }` — Role is "manager" or "member"
- **TeamWorkspaceAccess**: `{ Id, TeamId, WorkspaceId, AccessLevel, CanPlan, CanApply, CanDestroy, CanManageVariables, CanManageSettings, CanDelete, CreatedAt }`
- **OrganizationMember**: `{ Id, OrganizationId, UserId, Role, JoinedAt }` — Role is "admin", "manager", "operator", or "viewer"

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Available members equals set difference

*For any* team in an organization, the list returned by the available-members endpoint SHALL equal the set of active organization members minus the set of users who already have a TeamMember record for that team. Equivalently, for any user in the result, that user must be an active org member AND must not be a current team member; and for any active org member not in the result, that user must already be a team member.

**Validates: Requirements 1.2, 4.1, 4.4, 5.2**

### Property 2: Effective access equals OR-merge of team-workspace access

*For any* user who is not an org admin and has one or more team memberships with workspace access, the effective permissions for each workspace SHALL equal the logical OR of all boolean permission flags across all TeamWorkspaceAccess records from the user's teams, and the access level SHALL equal the highest access level (admin > write > plan > read) across those records. The contributing teams list SHALL contain exactly the names of teams that have a TeamWorkspaceAccess record for that workspace.

**Validates: Requirements 8.1, 8.2, 8.3, 10.1, 10.3**

### Property 3: Team member role validation rejects invalid values

*For any* string that is not "manager" or "member", the PUT `/api/v1/teams/{teamId}/members/{userId}` endpoint SHALL return HTTP 400. Conversely, for any string that is "manager" or "member", the endpoint SHALL accept the value and update the record.

**Validates: Requirements 3.2**

### Property 4: Every permission-changing action produces an audit log entry

*For any* permission-changing operation (member added, member removed, role changed, workspace access granted, workspace access revoked, permissions updated, org role changed), the system SHALL create an AccessAuditLog entry with the correct action type, actor ID, target entity IDs, and timestamp. The audit entry's details field SHALL accurately reflect the change (e.g., previous and new role values for role changes, changed permission flags for permission updates).

**Validates: Requirements 11.1, 11.2, 11.3, 11.4, 11.5, 11.6, 11.7**

### Property 5: Audit log pagination returns correctly sorted pages

*For any* set of audit log entries and any valid page/pageSize parameters, the returned page SHALL contain at most pageSize entries, sorted by timestamp descending. The total count SHALL equal the number of entries matching the filter criteria. For sequential pages, no entry SHALL appear in more than one page, and the union of all pages SHALL equal the full filtered result set.

**Validates: Requirements 12.1**

### Property 6: Management controls hidden for non-managers

*For any* team where the current user's TeamMember role is "member" (not "manager") and the user is not an org admin, the Team_Management_Page SHALL not render the "Add Member" button, "Remove" buttons, or role dropdowns for that team's member list.

**Validates: Requirements 13.4**

## Error Handling

### Backend Error Handling

| Scenario | HTTP Status | Error Code | Message |
|----------|-------------|------------|---------|
| Update role with invalid value | 400 | INVALID_ROLE | "Role must be 'manager' or 'member'" |
| Update role for non-existent member | 404 | — | Standard 404 |
| Available members for non-existent team | 404 | — | Standard 404 |
| Effective access for non-existent user | 404 | — | Standard 404 |
| Audit log access by non-admin | 403 | FORBIDDEN | "Only organization admins can view the audit log" |
| Missing org context header | 400 | — | "Organization context required" |

### Frontend Error Handling

- **Optimistic updates with rollback**: Role dropdown changes and permission flag toggles apply optimistically. On API failure, the UI reverts to the previous value and shows a toast error.
- **Member picker errors**: If the available-members endpoint fails, the picker shows "Failed to load members" with a retry option.
- **Effective access loading**: Shows a skeleton loader while fetching. On error, shows "Unable to load access summary" with retry.
- **Audit log errors**: Shows "Failed to load audit log" with retry. Filter/search errors are handled client-side (no API call on invalid input).

## Testing Strategy

### Unit Tests (Example-Based)

- **Backend endpoint tests**: Verify each new endpoint returns correct status codes and response shapes for happy path, not-found, and forbidden scenarios.
- **Frontend component tests**: Verify MemberPicker, TeamPicker render correctly, handle selection, and display empty states.
- **Frontend page tests**: Verify TeamManagementPage, UserManagementPage, and ProfilePage render new sections with mock data.
- **Sidebar gating tests**: Verify correct links appear for each role (admin, operator, viewer).
- **Error handling tests**: Verify rollback behavior on failed API calls, error message display.

### Property-Based Tests

Property-based testing is appropriate for this feature because the core logic involves set operations (available members = set difference), permission merging (OR across boolean flags), input validation (role values), and audit log invariants — all of which are pure functions with clear input/output behavior and large input spaces.

- **Library**: [FsCheck](https://fscheck.github.io/FsCheck/) for .NET backend, [fast-check](https://fast-check.dev/) for TypeScript frontend
- **Minimum iterations**: 100 per property
- **Tag format**: `Feature: complete-access-management, Property {N}: {title}`

| Property | Test Target | Generator Strategy |
|----------|-------------|-------------------|
| Property 1: Set difference | Available members endpoint / picker filter logic | Generate random org member lists (1-20 members) and random team member subsets. Verify result = active org members - team members. |
| Property 2: OR-merge | Effective access computation in PermissionService | Generate random TeamWorkspaceAccess records (1-5 teams, 1-10 workspaces, random boolean flags and access levels). Compute expected OR-merge. Verify endpoint returns matching result. |
| Property 3: Role validation | PUT team member role endpoint | Generate random strings (including edge cases: empty, whitespace, "Manager", "MEMBER", "admin", numbers). Verify only "manager" and "member" return 200. |
| Property 4: Audit logging | All permission-changing controller actions | Generate random valid operations (add member, remove member, change role, etc.). Execute each. Verify a matching AccessAuditLog entry exists with correct fields. |
| Property 5: Pagination | Audit log query endpoint | Generate random audit entries (10-100). Query with random page/pageSize. Verify sorting, page size, total count, and no duplicates across pages. |
| Property 6: UI gating | TeamManagementPage rendering | Generate random team lists with random user roles per team. Verify management controls are present only for teams where user is manager or org admin. |

### Integration Tests

- End-to-end flow: Create team → add member → change role → assign workspace → update permissions → verify audit log contains all entries
- Profile page: Login as user with multiple team memberships → verify my-access endpoint returns correct merged permissions
- Authorization: Verify non-admin users get 403 on audit log endpoint, team managers can manage their teams but not others

