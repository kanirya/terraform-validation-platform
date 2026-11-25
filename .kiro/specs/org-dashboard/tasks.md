# Implementation Plan: Organization Dashboard

## Overview

Build a full organization dashboard with a single backend aggregation endpoint (`GET /api/v1/dashboard`) and a React frontend page replacing the current placeholder `Dashboard.tsx`. The backend uses `DashboardService` to aggregate workspace health, recent runs, resource summaries, cost overview, and admin-only team activity — all scoped by team-based access control. The frontend consumes this via React Query with 30-second auto-refresh.

## Tasks

- [x] 1. Create backend DTOs and service interface
  - [x] 1.1 Create `DashboardDtos.cs` in `src/TerraformValidation.Application/DTOs/`
    - Define all record types: `DashboardResponse`, `WorkspaceHealthDto`, `RecentRunDto`, `ResourceSummaryDto`, `ResourceTypeCount`, `CostOverviewDto`, `WorkspaceCostDto`, `RecentWorkspaceDto`, `TeamActivityDto`, `AuditEntryDto`
    - Match the exact shapes specified in the design document
    - _Requirements: 1.1, 2.1, 3.2, 4.1, 6.1, 7.1_

  - [x] 1.2 Create `IDashboardService.cs` interface in `src/TerraformValidation.Application/Interfaces/`
    - Define `Task<DashboardResponse> GetDashboardAsync(Guid userId, Guid orgId, CancellationToken ct)`
    - _Requirements: 1.1_

- [x] 2. Implement DashboardService
  - [x] 2.1 Create `DashboardService.cs` in `src/TerraformValidation.Infrastructure/Services/`
    - Inject `PlatformDbContext` and `ILogger<DashboardService>`
    - Implement accessible workspace resolution: admin sees all org workspaces, non-admin sees only team-assigned workspaces (mirror `WorkspacesController.List()` pattern using `TeamMember` → `TeamWorkspaceAccess` join)
    - _Requirements: 1.2, 1.3_

  - [x] 2.2 Implement workspace health aggregation in `DashboardService`
    - Query the most recent run per accessible workspace
    - Classify each workspace: `Success` → healthy, `Failed`/`TimedOut` → errored, `Running`/`Queued` → running, no runs → idle
    - Return `WorkspaceHealthDto` with total, healthy, errored, running, idle counts
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5_

  - [x] 2.3 Implement recent runs query in `DashboardService`
    - Query 20 most recent runs across accessible workspaces, ordered by `CreatedAt` descending
    - Include `RunId`, `WorkspaceId`, `WorkspaceName`, `Status`, `DurationMs`, `InitiatedBy`, `CreatedAt`
    - _Requirements: 3.1, 3.2_

  - [x] 2.4 Implement resource summary aggregation in `DashboardService`
    - For each accessible workspace, find the most recent successful run with a `Report` containing non-null `PlanSummary`
    - Sum `PlanSummary.TotalChanges` for `totalResources`
    - Parse `RiskClassifications` to extract resource types and counts, take top 10 by count descending
    - _Requirements: 4.1, 4.2, 4.3_

  - [x] 2.5 Implement cost overview aggregation in `DashboardService`
    - For each accessible workspace, find the most recent successful run with a `Report` containing non-null `CostEstimation`
    - Sum `CostEstimation.TotalMonthlyCost` for `totalMonthlyCost`
    - Take top 5 workspaces by monthly cost descending
    - _Requirements: 7.1, 7.2, 7.3_

  - [x] 2.6 Implement recent workspaces query in `DashboardService`
    - Query 5 most recently updated accessible workspaces ordered by `UpdatedAt` descending
    - _Requirements: 5.3_

  - [x] 2.7 Implement team activity aggregation in `DashboardService` (admin-only)
    - Query 10 most recent `AccessAuditLog` entries for the org, ordered by `Timestamp` descending, joining `Actor`, `TargetUser`, `Team`, `Workspace` for display names
    - Count active org members (`IsActive = true`)
    - Query 5 most recent permission-related audit entries (actions: `workspace_access_granted`, `workspace_access_revoked`, `permissions_updated`, `org_role_changed`, `role_changed`)
    - Return `null` for non-admin users
    - _Requirements: 1.4, 6.1, 6.2, 6.3, 6.4_

  - [x] 2.8 Wire up `GetDashboardAsync` to call all section methods, using `Task.WhenAll` for parallel execution where possible
    - Wrap individual section queries in try/catch so a single section failure returns defaults rather than failing the entire response
    - _Requirements: 1.1_

- [x] 3. Create DashboardController
  - [x] 3.1 Create `DashboardController.cs` in `src/TerraformValidation.Api/Controllers/`
    - `[Route("api/v1/dashboard")]`, `[Authorize(Policy = "ViewerOrAbove")]`
    - Single `[HttpGet]` action extracting `userId` from JWT claims and `orgId` from `HttpContext.Items["OrgId"]`
    - Delegate to `IDashboardService.GetDashboardAsync`
    - Return 200 OK with `DashboardResponse`, or 500 with `{ error: { code: "DASHBOARD_ERROR", message } }` on failure
    - _Requirements: 1.1, 1.5, 1.6_

  - [x] 3.2 Register `IDashboardService` / `DashboardService` in DI container (Program.cs or service registration)
    - _Requirements: 1.1_

- [x] 4. Checkpoint
  - Ensure backend compiles and all existing tests pass. Ask the user if questions arise.

- [ ] 5. Backend property-based tests
  - [ ]* 5.1 Write property test: Access-scoped dashboard data
    - **Property 1: Access-scoped dashboard data**
    - Generate random orgs with workspaces, teams, members, and runs using FsCheck
    - Verify that dashboard response for admin includes all org workspaces, and for non-admin includes only team-assigned workspaces
    - **Validates: Requirements 1.2, 1.3**

  - [ ]* 5.2 Write property test: Workspace health classification correctness
    - **Property 2: Workspace health classification correctness**
    - Generate workspaces with random run histories
    - Verify health classification matches the most recent run status, and sum of health counts equals total workspace count
    - **Validates: Requirements 2.2, 2.3, 2.4, 2.5**

  - [ ]* 5.3 Write property test: Team activity conditional inclusion
    - **Property 3: Team activity conditional inclusion**
    - Generate random user/org combinations with varying roles
    - Verify `teamActivity` is non-null iff user is admin
    - **Validates: Requirements 1.4, 6.1**

  - [ ]* 5.4 Write property test: Recent runs ordering and limit
    - **Property 4: Recent runs ordering and limit**
    - Generate random sets of runs across workspaces
    - Verify `recentRuns` has at most 20 entries, all from accessible workspaces, ordered by `createdAt` descending
    - **Validates: Requirements 3.1**

  - [ ]* 5.5 Write property test: Resource summary aggregation
    - **Property 5: Resource summary aggregation**
    - Generate workspaces with random successful runs containing plan summaries
    - Verify `totalResources` equals sum of `planSummary.totalChanges` from each workspace's most recent successful run
    - **Validates: Requirements 4.2**

  - [ ]* 5.6 Write property test: Top resource types limit and ordering
    - **Property 6: Top resource types limit and ordering**
    - Generate random resource type aggregation data
    - Verify `topResourceTypes` has at most 10 entries, ordered by count descending
    - **Validates: Requirements 4.3**

  - [ ]* 5.7 Write property test: Active member count accuracy
    - **Property 7: Active member count accuracy**
    - Generate random org members with varying `IsActive` states
    - Verify `activeMemberCount` equals count of active members
    - **Validates: Requirements 6.3**

  - [ ]* 5.8 Write property test: Audit entries limit and ordering
    - **Property 8: Audit entries limit and ordering**
    - Generate random audit log entries
    - Verify `recentAuditEntries` has at most 10 entries, ordered by timestamp descending
    - **Validates: Requirements 6.2**

  - [ ]* 5.9 Write property test: Permission changes filtering and ordering
    - **Property 9: Permission changes filtering and ordering**
    - Generate random audit entries with mixed action types
    - Verify `recentPermissionChanges` has at most 5 entries, all with permission-related actions, ordered by timestamp descending
    - **Validates: Requirements 6.4**

  - [ ]* 5.10 Write property test: Cost aggregation accuracy
    - **Property 10: Cost aggregation accuracy**
    - Generate workspaces with random successful runs containing cost estimation data
    - Verify `totalMonthlyCost` equals sum of `costEstimation.totalMonthlyCost` from each workspace's most recent successful run
    - **Validates: Requirements 7.2**

  - [ ]* 5.11 Write property test: Top workspaces cost limit and ordering
    - **Property 11: Top workspaces cost limit and ordering**
    - Generate random cost aggregation results
    - Verify `topWorkspaces` has at most 5 entries, ordered by `monthlyCost` descending
    - **Validates: Requirements 7.3**

- [x] 6. Add frontend API client and types
  - [x] 6.1 Add dashboard TypeScript interfaces to `packages/frontend/src/api/client.ts`
    - Define `DashboardResponse`, `WorkspaceHealthDto`, `RecentRunDto`, `ResourceSummaryDto`, `ResourceTypeCount`, `CostOverviewDto`, `WorkspaceCostDto`, `RecentWorkspaceDto`, `TeamActivityDto`, `AuditEntryDto`
    - Add `getDashboard()` function calling `GET /api/v1/dashboard`
    - _Requirements: 1.1_

  - [x] 6.2 Create `useDashboard.ts` hook in `packages/frontend/src/hooks/`
    - Wrap `useQuery` with `queryKey: ['dashboard']`, `refetchInterval: 30000`, `refetchIntervalInBackground: false`
    - _Requirements: 8.1, 8.4_

- [x] 7. Implement Dashboard page
  - [x] 7.1 Replace `packages/frontend/src/pages/Dashboard.tsx` with the new org dashboard
    - Create CSS module `Dashboard.module.css` for dashboard layout and section styling
    - Render skeleton loading placeholders while data is loading
    - Render error state with "Retry" button on API failure
    - Render empty state with "Create your first workspace" CTA when no workspaces exist
    - _Requirements: 10.1, 10.2, 10.3_

  - [x] 7.2 Implement Workspace Health Status Cards section
    - Render one Status Card per health category (healthy, errored, running, idle) with count and color-coded indicator
    - Display total workspace count prominently
    - _Requirements: 2.6, 2.7_

  - [x] 7.3 Implement Recent Runs Activity section
    - Render each run entry with workspace name, status badge, duration (human-readable), triggering user, relative timestamp
    - Navigate to `/app/{orgSlug}/workspaces/{workspaceId}/runs/{runId}` on click
    - Show empty state message when no runs
    - _Requirements: 3.3, 3.4, 3.5_

  - [x] 7.4 Implement Resource Summary section
    - Display total managed resource count and top resource types with counts
    - Show zero count with informational message when no data
    - _Requirements: 4.4, 4.5_

  - [x] 7.5 Implement Quick Actions section
    - "New Workspace" button navigating to workspace creation flow
    - "Trigger Run" dropdown listing recent workspaces (visible for operator/admin, hidden for viewer) using `useOrgRole` hook
    - "Recent Workspaces" list (up to 5) as clickable links navigating to `/app/{orgSlug}/workspaces/{workspaceId}`
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.5_

  - [x] 7.6 Implement Team Activity Panel (admin-only)
    - Conditionally render only when `teamActivity` is non-null
    - Show recent audit entries with action description, actor name, relative timestamp
    - Show active member count
    - Show recent permission changes
    - _Requirements: 6.1, 6.5, 6.6_

  - [x] 7.7 Implement Cost Overview Panel
    - Display total monthly cost and top 5 most expensive workspaces
    - Hide panel entirely when no cost data available (`totalMonthlyCost === 0` and empty `topWorkspaces`)
    - _Requirements: 7.4, 7.5_

- [x] 8. Checkpoint
  - Ensure frontend compiles and all sections render correctly. Ask the user if questions arise.

- [x] 9. Dashboard route and navigation wiring
  - [x] 9.1 Add dashboard route to `packages/frontend/src/main.tsx`
    - Add `<Route path="dashboard" element={<Dashboard />} />` inside the `app/:orgSlug` route group
    - Change the `<Route index>` redirect from `workspaces` to `dashboard`
    - _Requirements: 9.1, 9.2_

  - [x] 9.2 Add "Dashboard" nav item to `packages/frontend/src/components/layout/Sidebar.tsx`
    - Insert as the first item in `ALL_NAV_ITEMS` with `{ label: 'Dashboard', icon: '📊', pathSuffix: 'dashboard', minRole: 'viewer' }`
    - _Requirements: 9.3, 9.4_

- [ ] 10. Backend unit tests
  - [ ]* 10.1 Write unit tests for `DashboardService` in `tests/TerraformValidation.UnitTests/`
    - Test workspace health classification with specific known run statuses
    - Test edge case: workspace with only cancelled runs → idle
    - Test empty organization (no workspaces, no runs)
    - Test admin vs non-admin response shape differences (teamActivity null vs non-null)
    - _Requirements: 2.2, 2.3, 2.4, 2.5, 1.4_

- [x] 11. Final checkpoint
  - Ensure all backend and frontend code compiles, all tests pass, and the dashboard route is wired correctly. Ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Backend uses C# with ASP.NET Core; frontend uses TypeScript with React
- Property tests use FsCheck.Xunit against DashboardService with EF Core InMemory provider
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation
