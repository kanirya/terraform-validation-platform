# Design Document: Search and Tags

## Overview

This feature adds two complementary capabilities to the Terraform Validation Platform:

1. **Org-Wide Run History Search** — A new "Runs" page accessible from the sidebar that aggregates runs across all workspaces in an organization. It provides full-text search, multi-field filtering (status, date range, workspace, environment), sorting (created date, duration, status), and server-side pagination.

2. **Workspace Tag Management** — Backend persistence for workspace tags (JSON column on `WorkspaceEntity`), CRUD API endpoints with validation, autocomplete from existing org tags, a management UI on the workspace settings tab, server-side tag filtering on the workspace list, and bulk tag operations.

Both features build on existing infrastructure: the `SearchService`/`ISearchService` for run queries, the `WorkspacesController` for workspace operations, and the React frontend with `@tanstack/react-query`.

## Architecture

```mermaid
graph TD
    subgraph Frontend
        RP[RunsPage] -->|search/filter/sort/paginate| AC[api/client.ts]
        WLP[WorkspaceListPage] -->|tag filter, bulk tag| AC
        ST[SettingsTab] -->|tag CRUD, autocomplete| AC
    end

    subgraph API Layer
        AC -->|GET /api/v1/runs/search| RC[RunsController]
        AC -->|PUT /api/v1/workspaces/:id/tags| WC[WorkspacesController]
        AC -->|GET /api/v1/workspaces/tags| WC
        AC -->|GET /api/v1/workspaces?tags=| WC
    end

    subgraph Services
        RC --> SS[SearchService]
        WC --> TS[TagService]
    end

    subgraph Data
        SS --> RR[IRunRepository / PlatformDbContext]
        TS --> DB[(PostgreSQL)]
        RR --> DB
    end
```

The architecture is straightforward:
- The existing `SearchService` is extended with workspace ID filtering, general-purpose text search across multiple fields, and duration sorting.
- A new `TagService` handles tag validation, persistence, and autocomplete queries.
- The frontend adds a new `RunsPage` component and extends `WorkspaceListPage` and `SettingsTab` with tag features.

## Components and Interfaces

### Backend

#### SearchService (Extended)

The existing `SearchService` is enhanced to support:
- **Workspace ID filter**: Optional `Guid? WorkspaceId` on `SearchFilters` to scope runs to a specific workspace.
- **General text search**: A new `string? Query` field on `SearchQuery` that searches across run ID, workspace name, environment, status, and initiated-by fields simultaneously (replacing the single-field `TextSearch`).
- **Duration sorting**: Add `"duration"` as a valid sort field in `ApplySort`.
- **Org scoping**: Filter runs by the workspace's `OrganizationId` to ensure org isolation.

```csharp
// Extended SearchFilters
public record SearchFilters(
    List<string>? Environments,
    List<string>? Statuses,
    string? InitiatedBy,
    DateRange? DateRange,
    Guid? WorkspaceId);  // NEW

// Extended SearchQuery
public record SearchQuery(
    SearchFilters? Filters,
    TextSearch? TextSearch,
    Pagination Pagination,
    SortSpec? SortBy,
    string? Query);  // NEW: general-purpose text search
```

#### TagService (New)

```csharp
public interface ITagService
{
    Task<List<string>> GetTagsAsync(Guid workspaceId, CancellationToken ct);
    Task SetTagsAsync(Guid workspaceId, List<string> tags, CancellationToken ct);
    Task<List<string>> GetOrgTagsAsync(Guid orgId, string? prefix, CancellationToken ct);
}
```

Responsibilities:
- **Validation**: Each tag must be non-empty, max 50 chars, lowercase alphanumeric + hyphens + underscores. Max 20 tags per workspace.
- **Persistence**: Tags stored as a JSON column (`jsonb`) on the `workspaces` table.
- **Autocomplete**: Query distinct tags across all workspaces in an org, optionally filtered by prefix, sorted alphabetically.

#### WorkspacesController (Extended)

New endpoints:
- `PUT /api/v1/workspaces/{id}/tags` — Replace workspace tags (admin only).
- `GET /api/v1/workspaces/tags?prefix=` — List distinct org tags with optional prefix filter.
- `GET /api/v1/workspaces?tags=tag1,tag2` — Existing list endpoint extended with tag filtering.

#### RunsController (Extended)

The existing `GET /api/v1/runs/search` endpoint is extended to accept:
- `workspaceId` query parameter
- `query` parameter for general text search
- `sortBy=duration` support

### Frontend

#### RunsPage (New)

A new page at `/app/{orgSlug}/runs` with:
- Text search input
- Filter dropdowns: status (multi-select), date range picker, workspace selector, environment selector
- Sortable table columns: created date, duration, status
- Pagination controls with page size selector (10, 25, 50, 100)
- Default: sorted by created date descending, page size 25

#### WorkspaceListPage (Extended)

- Server-side tag filtering replaces client-side filtering
- Bulk selection mode with checkboxes
- "Add Tag" bulk action with autocomplete input

#### SettingsTab (Extended)

- "Tags" section with removable chip display
- Tag input with autocomplete from org tags
- Read-only mode for viewer/operator roles

#### Sidebar (Extended)

- New "Runs" nav item with 🔍 icon, visible to viewer role and above, positioned after "Workspaces"

### API Client (Extended)

```typescript
// New functions
export function searchRuns(params: RunSearchParams): Promise<SearchResult<RunSearchItem>>;
export function updateWorkspaceTags(workspaceId: string, tags: string[]): Promise<void>;
export function getOrgTags(prefix?: string): Promise<string[]>;

// Extended
export function listWorkspaces(params?: { tags?: string[] }): Promise<Workspace[]>;
```

## Data Models

### WorkspaceEntity (Extended)

```csharp
public class WorkspaceEntity
{
    // ... existing properties ...
    public List<string> Tags { get; set; } = new();  // NEW
}
```

EF Core configuration addition:
```csharp
builder.Property(w => w.Tags)
    .HasColumnName("tags")
    .HasColumnType("jsonb")
    .HasDefaultValueSql("'[]'::jsonb");
```

### SearchQuery / SearchFilters (Extended)

As shown in Components section — `WorkspaceId` added to `SearchFilters`, `Query` added to `SearchQuery`.

### Frontend Types

```typescript
// New types for the Runs page
export interface RunSearchParams {
  query?: string;
  statuses?: string[];
  dateFrom?: string;
  dateTo?: string;
  workspaceId?: string;
  environment?: string;
  sortBy?: 'createdAt' | 'duration' | 'status';
  sortDir?: 'asc' | 'desc';
  page?: number;
  pageSize?: number;
}

export interface RunSearchItem {
  id: string;
  workspaceId: string;
  workspaceName: string;
  environment: string;
  status: string;
  initiatedBy: string;
  createdAt: string;
  durationMs: number | null;
}

export interface SearchResult<T> {
  items: T[];
  total: number;
  page: number;
  pageSize: number;
}
```


## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: General text search matches across multiple fields

*For any* set of runs and *for any* non-empty query string, the SearchService SHALL return exactly those runs where at least one of the following fields contains the query (case-insensitive): run ID, workspace name, environment name, status, or initiated-by. No matching run shall be excluded and no non-matching run shall be included.

**Validates: Requirements 2.2**

### Property 2: Combined filters produce intersection (AND logic)

*For any* set of runs and *for any* combination of active filters (status set, date range, workspace ID, environment), the SearchService SHALL return only runs that satisfy ALL active filters simultaneously. The result must equal the intersection of applying each filter individually.

**Validates: Requirements 3.2, 3.3, 3.4, 3.5, 3.6**

### Property 3: Sorting produces correctly ordered results

*For any* set of runs and *for any* valid sort field (createdAt, duration, status) and direction (asc, desc), the SearchService SHALL return results where each consecutive pair of items is ordered correctly according to the specified field and direction.

**Validates: Requirements 4.2, 6.3**

### Property 4: Pagination returns the correct slice

*For any* list of N filtered/sorted runs, *for any* valid page number P and page size S, the SearchService SHALL return items corresponding to indices `[(P-1)*S, min(P*S, N))` of the full result set, and the total count SHALL equal N.

**Validates: Requirements 5.3**

### Property 5: Organization scoping prevents cross-org leakage

*For any* set of runs belonging to multiple organizations, when the SearchService is queried in the context of organization X, every returned run SHALL belong to a workspace in organization X. No run from any other organization shall appear.

**Validates: Requirements 6.4**

### Property 6: Tag set/get round trip

*For any* workspace and *for any* valid list of tags, after calling SetTags with that list, calling GetTags SHALL return the exact same list (order-preserved).

**Validates: Requirements 8.1**

### Property 7: Tag validation accepts valid tags and rejects invalid tags

*For any* string, the tag validator SHALL accept it if and only if it matches `^[a-z0-9_-]{1,50}$`. *For any* list of tags, the validator SHALL accept the list if and only if it contains at most 20 tags and every tag individually passes validation.

**Validates: Requirements 8.3, 8.4, 8.5**

### Property 8: Tag autocomplete returns correct prefix-filtered, sorted, distinct tags

*For any* set of workspaces with tags in an organization and *for any* prefix string, the GetOrgTags endpoint SHALL return exactly the distinct set of tags (across all workspaces in that org) that start with the prefix (case-insensitive), sorted alphabetically, with no duplicates.

**Validates: Requirements 9.1, 9.2, 9.3**

### Property 9: Workspace tag filtering returns workspaces containing all filter tags

*For any* set of workspaces with tags and *for any* set of filter tags, the workspace list endpoint SHALL return exactly those workspaces whose tag set is a superset of the filter tag set (AND logic).

**Validates: Requirements 10.2**

## Error Handling

| Scenario | Response | Details |
|---|---|---|
| Invalid tag format | 400 Bad Request | Message specifies which tag failed and the validation rule |
| Too many tags (>20) | 400 Bad Request | Message states the 20-tag limit |
| Non-admin modifies tags | 403 Forbidden | Standard auth error |
| Workspace not found (tag ops) | 404 Not Found | Standard not-found error |
| Invalid sort field | 400 Bad Request | Message lists valid sort fields |
| Invalid page/pageSize | 400 Bad Request | Page must be ≥1, pageSize must be in {10, 25, 50, 100} |
| Bulk tag partial failure | 200 with error details | Frontend shows error toast identifying failed workspaces |
| Search query too long (>200 chars) | 400 Bad Request | Message states max query length |

All errors follow the existing `{ error: { code, message } }` response format used throughout the API.

## Testing Strategy

### Property-Based Tests (C# with FsCheck or similar)

Each correctness property maps to a property-based test with minimum 100 iterations:

- **SearchService tests**: Properties 1–5 test the search/filter/sort/pagination logic using in-memory run collections. Generate random `Run` objects with varied fields, apply the SearchService methods, and verify the properties hold.
- **TagService tests**: Properties 6–9 test tag validation, round-trip persistence, autocomplete, and workspace filtering. Generate random tag strings and workspace collections.

Property-based testing library: **FsCheck** (C# / .NET) for backend service logic.

Tag format: `// Feature: search-and-tags, Property {N}: {title}`

### Unit Tests (Example-Based)

- Sidebar renders "Runs" nav item for viewer role (Req 1.1)
- RunsPage renders all required columns (Req 1.3)
- RunsPage renders search input, filter controls, pagination (Req 2.1, 3.1, 5.1, 5.2)
- Default sort is createdAt descending (Req 4.3)
- Default pagination is page 1, size 25 (Req 5.4)
- Workspace created without tags defaults to empty list (Req 7.3)
- Non-admin tag modification returns 403 (Req 8.2)
- SettingsTab renders tags as read-only for viewer/operator (Req 11.6)
- Bulk tag error toast shows failed workspace names (Req 12.5)
- Bulk tag success toast and list refresh (Req 12.6)

### Integration Tests

- Tag persistence round-trip through PostgreSQL jsonb column (Req 7.2)
- RunsController search endpoint accepts workspaceId and query params (Req 6.1, 6.2)
- WorkspacesController list endpoint accepts tags param (Req 10.1)
- Bulk tag operations send correct API requests (Req 12.4)
