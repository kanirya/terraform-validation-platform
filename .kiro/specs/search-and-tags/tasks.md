# Implementation Plan: Search and Tags

## Overview

This plan implements two features: (1) an org-wide Runs page with full-text search, filtering, sorting, and pagination, and (2) workspace tag management with backend persistence, autocomplete, filtering, and bulk operations. The backend is C# / .NET with EF Core + PostgreSQL; the frontend is React + TypeScript.

## Tasks

- [x] 1. Extend backend search DTOs and SearchService
  - [x] 1.1 Add `WorkspaceId` to `SearchFilters`, add `Query` field to `SearchQuery` in `SearchDtos.cs`
    - Add `Guid? WorkspaceId` to `SearchFilters` record
    - Add `string? Query` to `SearchQuery` record
    - _Requirements: 6.1, 6.2_

  - [x] 1.2 Extend `SearchService` with general text search, workspace ID filter, duration sort, and org scoping
    - Implement general `Query` search across run ID, workspace name, environment, status, initiated-by
    - Add workspace ID filtering in `BuildFilters`
    - Add `"duration"` as a valid sort field in `ApplySort`
    - Filter runs by workspace `OrganizationId` for org isolation
    - _Requirements: 2.2, 3.2, 3.3, 3.4, 3.5, 3.6, 4.2, 6.3, 6.4_

  - [ ]* 1.3 Write property tests for SearchService (Properties 1–5)
    - **Property 1: General text search matches across multiple fields**
    - **Property 2: Combined filters produce intersection (AND logic)**
    - **Property 3: Sorting produces correctly ordered results**
    - **Property 4: Pagination returns the correct slice**
    - **Property 5: Organization scoping prevents cross-org leakage**
    - **Validates: Requirements 2.2, 3.2–3.6, 4.2, 5.3, 6.3, 6.4**

- [ ] 2. Checkpoint — Ensure search backend compiles and tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [x] 3. Add Tags property to WorkspaceEntity and implement TagService
  - [x] 3.1 Add `Tags` property to `WorkspaceEntity` and configure EF Core jsonb column
    - Add `public List<string> Tags { get; set; } = new();` to `WorkspaceEntity`
    - Add jsonb column configuration in `WorkspaceConfiguration`
    - Create EF Core migration for the new column
    - _Requirements: 7.1, 7.2, 7.3_

  - [x] 3.2 Create `ITagService` interface and `TagService` implementation
    - Implement `GetTagsAsync`, `SetTagsAsync`, `GetOrgTagsAsync` methods
    - Tag validation: non-empty, max 50 chars, lowercase alphanumeric + hyphens + underscores, max 20 per workspace
    - Autocomplete: distinct tags across org workspaces, prefix filter, sorted alphabetically
    - Register in DI container
    - _Requirements: 8.1, 8.3, 8.4, 8.5, 9.1, 9.2, 9.3_

  - [ ]* 3.3 Write property tests for TagService (Properties 6–9)
    - **Property 6: Tag set/get round trip**
    - **Property 7: Tag validation accepts valid tags and rejects invalid tags**
    - **Property 8: Tag autocomplete returns correct prefix-filtered, sorted, distinct tags**
    - **Property 9: Workspace tag filtering returns workspaces containing all filter tags**
    - **Validates: Requirements 8.1, 8.3–8.5, 9.1–9.3, 10.2**

- [x] 4. Extend WorkspacesController with tag endpoints and tag filtering
  - Add `PUT /api/v1/workspaces/{id}/tags` endpoint (admin only) to replace workspace tags
  - Add `GET /api/v1/workspaces/tags?prefix=` endpoint for org-wide tag autocomplete
  - Extend `GET /api/v1/workspaces` list endpoint with optional `tags` query parameter (AND filtering)
  - Return 403 for non-admin tag modifications, 400 for validation failures
  - _Requirements: 8.1, 8.2, 8.4, 8.5, 9.1, 9.2, 9.3, 10.1, 10.2, 10.3_

- [ ] 5. Checkpoint — Ensure backend compiles, tag endpoints work, all tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [x] 6. Add frontend API client functions and types
  - Add `RunSearchParams`, `RunSearchItem`, `SearchResult<T>` types to `types/index.ts`
  - Add `searchRuns`, `updateWorkspaceTags`, `getOrgTags` functions to `api/client.ts`
  - Extend `listWorkspaces` to accept optional `tags` parameter
  - _Requirements: 6.1, 6.2, 8.1, 9.1, 10.1_

- [x] 7. Add "Runs" nav item to Sidebar and create RunsPage
  - [x] 7.1 Add "Runs" nav item with 🔍 icon to `Sidebar.tsx` after "Workspaces", visible to viewer role and above
    - _Requirements: 1.1_

  - [x] 7.2 Create `RunsPage.tsx` with search, filters, sortable table, and pagination
    - Text search input for general query
    - Filter dropdowns: status (multi-select), date range, workspace selector, environment selector
    - Sortable table columns: run ID, workspace name, environment, status, initiated by, created date, duration
    - Pagination controls with page size selector (10, 25, 50, 100)
    - Default sort: createdAt descending, page size 25
    - Wire to `searchRuns` API client function
    - Add route in app router
    - _Requirements: 1.2, 1.3, 2.1, 2.3, 3.1, 4.1, 4.3, 5.1, 5.2, 5.4_

  - [ ]* 7.3 Write unit tests for RunsPage
    - Test that all required columns render
    - Test search input and filter controls render
    - Test default sort and pagination values
    - _Requirements: 1.3, 2.1, 4.3, 5.4_

- [x] 8. Add tag management UI to workspace settings and extend WorkspaceListPage
  - [x] 8.1 Add "Tags" section to `SettingsPage.tsx` (or workspace detail settings tab)
    - Display current tags as removable chips
    - Tag input with autocomplete from org tags
    - Read-only mode for viewer/operator roles
    - Persist changes via `updateWorkspaceTags` API call
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5, 11.6_

  - [x] 8.2 Extend `WorkspaceListPage.tsx` with server-side tag filtering and bulk tag operations
    - Replace client-side tag filtering with server-side `tags` query parameter
    - Add bulk selection mode with checkboxes
    - Add "Add Tag" bulk action with autocomplete input
    - Show error/success toasts for bulk operations
    - _Requirements: 10.1, 10.2, 12.1, 12.2, 12.3, 12.4, 12.5, 12.6_

  - [ ]* 8.3 Write unit tests for tag management UI
    - Test tags render as read-only for viewer/operator
    - Test bulk tag error toast shows failed workspace names
    - _Requirements: 11.6, 12.5_

- [ ] 9. Final checkpoint — Ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Property tests validate universal correctness properties from the design document
- The backend uses C# / .NET with FsCheck for property-based tests; the frontend uses TypeScript with React
