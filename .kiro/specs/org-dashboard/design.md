# Design Document: Organization Dashboard

## Overview

The Organization Dashboard provides a single-page overview of an organization's infrastructure state. It consists of two main parts:

1. A backend `GET /api/v1/dashboard` endpoint (DashboardController) that aggregates workspace health, recent runs, resource summaries, cost overview, and admin-only team activity into a single JSON response. The endpoint leverages the existing `PermissionService` and `PlatformDbContext` to enforce team-based access control — non-admins see only workspaces accessible through their team assignments, while admins see everything.

2. A React frontend page that replaces the current placeholder `Dashboard.tsx` with a full org dashboard consuming the new endpoint via React Query with 30-second auto-refresh.

### Design Rationale

- **Single endpoint**: One network call reduces latency and simplifies frontend data management. The backend performs all aggregation and access filtering server-side.
- **Reuse existing auth infrastructure**: The `PermissionService.IsOrgAdminAsync()` and `TeamMember`/`TeamWorkspaceAccess` join pattern already used in `WorkspacesController.List()` is reused for dashboard workspace scoping.
- **No new domain entities**: All dashboard data is derived from existing entities (`WorkspaceEntity`, `Run`, `Report`, `AccessAuditLog`, `OrganizationMember`). The endpoint returns a flat DTO.

## Architecture

```mermaid
graph TD
    subgraph Frontend
        DP[Dashboard Page] -->|React Query 30s| AC[API Client]
    end

    subgraph Backend
        AC -->|GET /api/v1/dashboard| DC[DashboardController]
        DC --> DS[DashboardService]
        DS --> PS[PermissionService]
        DS --> DB[(PlatformDbContext)]
        PS --> DB
    end

    subgraph Database
        DB --> WS[WorkspaceEntity]
        DB --> RN[Run + Report]
        DB --> AL[AccessAuditLog]
        DB --> OM[OrganizationMember]
        DB --> TM[TeamMember]
        DB --> TWA[TeamWorkspaceAccess]
    end
```

The request flow:
1. Frontend calls `GET /api/v1/dashboard` with auth token and `X-Organization-Id` header (existing pattern).
2. `OrgScopeMiddleware` extracts org context (existing).
3. `DashboardController` delegates to `DashboardService`.
4. `DashboardService` resolves accessible workspace IDs based on user role, then runs parallel queries for each dashboard section.
5. Response is returned as a single `DashboardResponse` DTO.

## Components and Interfaces

### Backend

#### DashboardController
- Location: `src/TerraformValidation.Api/Controllers/DashboardController.cs`
- Single action: `GET /api/v1/dashboard`
- Authorization: `[Authorize(Policy = "ViewerOrAbove")]`
- Extracts `userId` from JWT claims and `orgId` from `HttpContext.Items["OrgId"]` (set by `OrgScopeMiddleware`)
- Delegates to `DashboardService`

#### DashboardService
- Location: `src/TerraformValidation.Infrastructure/Services/DashboardService.cs`
- Interface: `IDashboardService` in `src/TerraformValidation.Application/Interfaces/IDashboardService.cs`
- Method: `Task<DashboardResponse> GetDashboardAsync(Guid userId, Guid orgId, CancellationToken ct)`
- Responsibilities:
  - Determine accessible workspace IDs (admin = all org workspaces, non-admin = team-filtered)
  - Query workspace health counts from latest run per workspace
  - Query 20 most recent runs across accessible workspaces
  - Aggregate resource counts from latest successful run reports
  - Aggregate cost data from latest successful run reports
  - Query team activity (audit log, member count, permission changes) — only for admins
  - Query 5 most recently updated workspaces for quick actions

#### DashboardResponse DTO
- Location: `src/TerraformValidation.Application/DTOs/DashboardDtos.cs`

```csharp
public record DashboardResponse(
    WorkspaceHealthDto WorkspaceHealth,
    List<RecentRunDto> RecentRuns,
    ResourceSummaryDto ResourceSummary,
    CostOverviewDto CostOverview,
    List<RecentWorkspaceDto> RecentWorkspaces,
    TeamActivityDto? TeamActivity  // null for non-admins
);
```

### Frontend

#### Dashboard Page
- Location: `packages/frontend/src/pages/Dashboard.tsx` (replaces existing placeholder)
- Uses `useQuery` with `queryKey: ['dashboard']` and `refetchInterval: 30000`
- Pauses refetch when `document.hidden` via `refetchIntervalInBackground: false`
- Sections: Status Cards, Recent Runs, Resource Summary, Quick Actions, Team Activity (admin), Cost Overview

#### API Client Addition
- Location: `packages/frontend/src/api/client.ts`
- New function: `getDashboard(): Promise<DashboardResponse>`
- New TypeScript interfaces for the dashboard response shape

#### Dashboard Hook
- Location: `packages/frontend/src/hooks/useDashboard.ts`
- Wraps `useQuery` with dashboard-specific configuration (30s refetch, background pause)

## Data Models

### DashboardResponse (Backend DTO)

```csharp
public record WorkspaceHealthDto(
    int Total, int Healthy, int Errored, int Running, int Idle);

public record RecentRunDto(
    Guid RunId, Guid WorkspaceId, string WorkspaceName,
    string Status, int? DurationMs, string InitiatedBy, DateTime CreatedAt);

public record ResourceSummaryDto(
    int TotalResources, List<ResourceTypeCount> TopResourceTypes);

public record ResourceTypeCount(string Type, int Count);

public record CostOverviewDto(
    decimal TotalMonthlyCost, string Currency,
    List<WorkspaceCostDto> TopWorkspaces);

public record WorkspaceCostDto(
    Guid WorkspaceId, string WorkspaceName, decimal MonthlyCost);

public record RecentWorkspaceDto(
    Guid WorkspaceId, string WorkspaceName, DateTime UpdatedAt);

public record TeamActivityDto(
    List<AuditEntryDto> RecentAuditEntries,
    int ActiveMemberCount,
    List<AuditEntryDto> RecentPermissionChanges);

public record AuditEntryDto(
    string Action, string ActorName, string? TargetUserName,
    string? TeamName, string? WorkspaceName, string? Details,
    DateTime Timestamp);
```

### Workspace Health Classification Logic

The health status is derived from the most recent run per workspace:

| Latest Run Status | Workspace Health |
|---|---|
| `Success` | `healthy` |
| `Failed`, `TimedOut` | `errored` |
| `Running`, `Queued` | `running` |
| No runs | `idle` |

### Accessible Workspace Resolution

```
IF user is org admin:
    accessible_workspaces = all workspaces WHERE OrganizationId = orgId
ELSE:
    user_team_ids = TeamMember WHERE UserId = userId → TeamId
    accessible_workspace_ids = TeamWorkspaceAccess WHERE TeamId IN user_team_ids → WorkspaceId
    accessible_workspaces = Workspaces WHERE Id IN accessible_workspace_ids AND OrganizationId = orgId
```

This mirrors the existing pattern in `WorkspacesController.List()`.

### Resource Summary Derivation

For each accessible workspace, find the most recent run with `Status = Success` that has a `Report` with a non-null `PlanSummary`. Sum `PlanSummary.TotalChanges` across workspaces for `totalResources`. For `topResourceTypes`, parse `RiskClassifications` from reports to extract resource types and counts, then take the top 10 by count.

### Cost Overview Derivation

For each accessible workspace, find the most recent run with `Status = Success` that has a `Report` with non-null `CostEstimation`. Sum `CostEstimation.TotalMonthlyCost` across workspaces. Take the top 5 workspaces by monthly cost.



## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Access-scoped dashboard data

*For any* organization with workspaces, teams, and members, the set of workspaces reflected in the dashboard response (health counts, recent runs, resource summary, cost overview) SHALL exactly equal the user's accessible workspace set: all org workspaces for admins, or only team-assigned workspaces for non-admins.

**Validates: Requirements 1.2, 1.3**

### Property 2: Workspace health classification correctness

*For any* workspace with a run history, the health classification SHALL be determined solely by the most recent run's status: `Success` → `healthy`, `Failed`/`TimedOut` → `errored`, `Running`/`Queued` → `running`, no runs → `idle`. The sum of all health category counts SHALL equal the total workspace count.

**Validates: Requirements 2.2, 2.3, 2.4, 2.5**

### Property 3: Team activity conditional inclusion

*For any* user and organization, the `teamActivity` field in the dashboard response SHALL be non-null if and only if the user has the `admin` role in that organization.

**Validates: Requirements 1.4, 6.1**

### Property 4: Recent runs ordering and limit

*For any* set of runs across accessible workspaces, the `recentRuns` array SHALL contain at most 20 entries, each from an accessible workspace, ordered by `createdAt` descending.

**Validates: Requirements 3.1**

### Property 5: Resource summary aggregation

*For any* set of accessible workspaces with successful runs containing plan summaries, `totalResources` SHALL equal the sum of `planSummary.totalChanges` from each workspace's most recent successful run.

**Validates: Requirements 4.2**

### Property 6: Top resource types limit and ordering

*For any* resource type aggregation result, the `topResourceTypes` array SHALL contain at most 10 entries, ordered by count descending.

**Validates: Requirements 4.3**

### Property 7: Active member count accuracy

*For any* organization, `activeMemberCount` SHALL equal the count of organization members where `IsActive` is true.

**Validates: Requirements 6.3**

### Property 8: Audit entries limit and ordering

*For any* set of audit log entries in an organization, `recentAuditEntries` SHALL contain at most 10 entries, ordered by timestamp descending.

**Validates: Requirements 6.2**

### Property 9: Permission changes filtering and ordering

*For any* set of audit log entries, `recentPermissionChanges` SHALL contain at most 5 entries, all with permission-related actions (`workspace_access_granted`, `workspace_access_revoked`, `permissions_updated`, `org_role_changed`, `role_changed`), ordered by timestamp descending.

**Validates: Requirements 6.4**

### Property 10: Cost aggregation accuracy

*For any* set of accessible workspaces with successful runs containing cost estimation data, `totalMonthlyCost` SHALL equal the sum of `costEstimation.totalMonthlyCost` from each workspace's most recent successful run.

**Validates: Requirements 7.2**

### Property 11: Top workspaces cost limit and ordering

*For any* cost aggregation result, the `topWorkspaces` array SHALL contain at most 5 entries, ordered by `monthlyCost` descending.

**Validates: Requirements 7.3**

## Error Handling

### Backend (DashboardController / DashboardService)

| Scenario | Response |
|---|---|
| No auth token | 401 Unauthorized (handled by ASP.NET auth middleware) |
| User not in org | 403 Forbidden (handled by OrgScopeMiddleware) |
| Database query failure | 500 Internal Server Error with error object `{ error: { code: "DASHBOARD_ERROR", message: "..." } }` |
| No workspaces accessible | 200 OK with zero counts, empty arrays — not an error |
| No cost data available | `costOverview.totalMonthlyCost = 0`, empty `topWorkspaces` array |
| No runs exist | `recentRuns = []`, all health counts = 0 except `idle` = total workspaces |

The service uses try/catch at the controller level. Individual section failures (e.g., cost aggregation fails) should not fail the entire dashboard — the service returns default/empty values for failed sections and logs the error.

### Frontend (Dashboard Page)

| Scenario | Behavior |
|---|---|
| Initial load in progress | Skeleton placeholders for each section |
| API returns error | Error message with "Retry" button, previous data retained if available |
| Network failure during auto-refresh | Previous data retained, retry on next 30s cycle (React Query default) |
| Empty data (no workspaces) | Empty state with "Create your first workspace" CTA |
| teamActivity is null (non-admin) | Team Activity Panel not rendered |
| costOverview has zero total | Cost Overview Panel hidden |

## Testing Strategy

### Property-Based Tests (Backend — C# with FsCheck)

The `DashboardService` contains pure aggregation logic that is well-suited for property-based testing. The service takes a set of workspaces, runs, reports, and audit entries and produces a deterministic dashboard response. We can test the aggregation logic in isolation by constructing in-memory data and verifying properties.

- Library: **FsCheck.Xunit** (integrates with the existing xUnit test project)
- Minimum 100 iterations per property test
- Tag format: `Feature: org-dashboard, Property {N}: {description}`
- Each property test references its design document property number

Properties 1–11 above will each be implemented as a single property-based test against the `DashboardService` with an in-memory `PlatformDbContext` (EF Core InMemory provider).

### Unit Tests (Backend)

- Workspace health classification with specific known run statuses
- Edge case: workspace with `Cancelled` status latest run (should be `idle`-like — actually `Cancelled` is not in the classification table, needs to map to a category; design decision: treat `Cancelled` same as no meaningful run, classify as `idle` if it's the only run, or look at the previous non-cancelled run)
- Edge case: workspace with only cancelled runs → `idle`
- Empty organization (no workspaces, no runs)
- Admin vs non-admin response shape differences

### Unit Tests (Frontend)

- Dashboard page renders all sections with mock data
- Skeleton loading state renders correctly
- Error state with retry button
- Empty state when no workspaces
- Team Activity Panel hidden for non-admin users
- Cost Overview Panel hidden when no cost data
- Run entry click navigates to correct path
- Workspace link click navigates to correct path
- "Trigger Run" dropdown visible for operator/admin, hidden for viewer

### Integration Tests

- `GET /api/v1/dashboard` returns 401 without auth token
- `GET /api/v1/dashboard` returns 403 for user not in org
- `GET /api/v1/dashboard` returns 200 with correct shape for authenticated user
- Dashboard route `/app/{orgSlug}/dashboard` renders the page
- Sidebar shows Dashboard as first nav item
