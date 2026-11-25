# Design Document: Terraform Cloud Parity

## Overview

This design adds four capabilities to bring the platform closer to Terraform Cloud feature parity:

1. **Variable Sets** — Shared variable groups (with CRUD, workspace assignment, and merge-at-run-time logic) that eliminate credential/configuration duplication across workspaces.
2. **Drift Detection** — A scheduled background service that runs `terraform plan -refresh-only` on configured workspaces, records drift reports, and notifies users of out-of-band changes.
3. **Run Triggers** — Workspace chaining where a successful apply on a source workspace automatically triggers a plan on configured destination workspaces, with circular dependency detection.
4. **UI Polish** — Skeleton screens, empty states, breadcrumb navigation, and consistent toast-based error/success feedback across the application.

The design follows existing patterns: EF Core domain entities, repository interfaces, service classes injected via DI, and a React + TypeScript frontend with React Query for data fetching and CSS Modules for styling.

## Architecture

### Backend Architecture

```mermaid
graph TD
    subgraph API Layer
        VSC[VariableSetsController]
        DRC[DriftController]
        RTC[RunTriggersController]
    end

    subgraph Services
        VSS[VariableSetService]
        VM[VariableMerger]
        DD[DriftDetector]
        RTS[RunTriggerService]
        CDC[CycleDetector]
    end

    subgraph Infrastructure
        PO[PipelineOrchestrator]
        EE[ExecutionEngine]
        NS[NotificationService]
        WH[WebhookManager]
        BG[BackgroundScheduler]
    end

    subgraph Persistence
        DB[(PostgreSQL)]
        CACHE[(Redis)]
    end

    VSC --> VSS
    DRC --> DD
    RTC --> RTS

    VSS --> DB
    VM --> VSS
    PO --> VM
    PO --> RTS

    DD --> EE
    DD --> NS
    DD --> WH
    BG --> DD

    RTS --> CDC
    RTS --> PO
    RTS --> DB

```

### Frontend Architecture

```mermaid
graph TD
    subgraph Pages
        VSP[VariableSetsPage]
        WDP[WorkspaceDetailPage]
        WSP[WorkspaceSettingsPage]
    end

    subgraph Components
        SKL[SkeletonScreen]
        ES[EmptyState]
        BC[Breadcrumbs]
        TN[ToastNotification]
        VSF[VariableSetForm]
        DRP[DriftPanel]
        RTP[RunTriggersPanel]
    end

    subgraph Hooks
        useVS[useVariableSets]
        useDrift[useDrift]
        useRT[useRunTriggers]
        useToast[useToast]
    end

    subgraph API
        CL[api/client.ts]
    end

    VSP --> VSF
    VSP --> useVS
    WDP --> DRP
    WDP --> useDrift
    WSP --> RTP
    WSP --> useRT

    useVS --> CL
    useDrift --> CL
    useRT --> CL
    useToast --> TN
```

### Design Decisions

| Decision | Choice | Rationale |
|----------|--------|-----------|
| Variable precedence | Workspace > workspace-specific sets (alpha) > global sets (alpha) | Matches Terraform Cloud behavior; alphabetical ordering is deterministic and predictable |
| Drift scheduling | Hosted background service with Redis-based distributed lock | Avoids external scheduler dependency; Redis lock prevents duplicate executions in multi-instance deployments |
| Cycle detection | DFS-based graph traversal at trigger creation time | Prevents circular dependencies upfront rather than detecting at runtime; O(V+E) complexity is acceptable for workspace counts |
| UI loading pattern | Skeleton screens over spinners | Better perceived performance; matches modern SaaS UX expectations |
| Toast auto-dismiss | 5 seconds with manual close | Balances visibility with non-intrusiveness |

## Components and Interfaces

### Backend Services

#### IVariableSetService

```csharp
public interface IVariableSetService
{
    Task<VariableSet> CreateAsync(Guid orgId, CreateVariableSetRequest request, CancellationToken ct);
    Task<VariableSet> GetByIdAsync(Guid id, CancellationToken ct);
    Task<List<VariableSet>> ListByOrgAsync(Guid orgId, CancellationToken ct);
    Task<VariableSet> UpdateAsync(Guid id, UpdateVariableSetRequest request, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);

    // Variables within a set
    Task<VariableSetVariable> AddVariableAsync(Guid setId, CreateVariableSetVariableRequest request, CancellationToken ct);
    Task<VariableSetVariable> UpdateVariableAsync(Guid setId, Guid varId, UpdateVariableSetVariableRequest request, CancellationToken ct);
    Task RemoveVariableAsync(Guid setId, Guid varId, CancellationToken ct);

    // Workspace assignments
    Task AssignWorkspaceAsync(Guid setId, Guid workspaceId, CancellationToken ct);
    Task UnassignWorkspaceAsync(Guid setId, Guid workspaceId, CancellationToken ct);
    Task<List<VariableSet>> GetApplicableForWorkspaceAsync(Guid workspaceId, CancellationToken ct);
}
```

#### IVariableMerger

```csharp
public interface IVariableMerger
{
    /// <summary>
    /// Merges workspace variables with all applicable variable set variables,
    /// applying precedence rules. Returns categorized merged variables.
    /// </summary>
    Task<MergedVariables> MergeForRunAsync(Guid workspaceId, CancellationToken ct);
}

public record MergedVariables(
    Dictionary<string, string> TerraformVariables,
    Dictionary<string, string> EnvironmentVariables,
    List<VariableSource> AuditSources);

public record VariableSource(string Key, string SourceType, string SourceName);
```

#### IDriftDetector

```csharp
public interface IDriftDetector
{
    Task<DriftSchedule> GetScheduleAsync(Guid workspaceId, CancellationToken ct);
    Task<DriftSchedule> UpdateScheduleAsync(Guid workspaceId, UpdateDriftScheduleRequest request, CancellationToken ct);
    Task<DriftReport> TriggerCheckAsync(Guid workspaceId, CancellationToken ct);
    Task<List<DriftReport>> GetReportsAsync(Guid workspaceId, int page, int pageSize, CancellationToken ct);
    Task<DriftReport> GetReportAsync(Guid reportId, CancellationToken ct);
    Task ExecuteScheduledChecksAsync(CancellationToken ct);
}
```

#### IRunTriggerService

```csharp
public interface IRunTriggerService
{
    Task<RunTrigger> CreateAsync(CreateRunTriggerRequest request, CancellationToken ct);
    Task DeleteAsync(Guid triggerId, CancellationToken ct);
    Task<List<RunTrigger>> GetByWorkspaceAsync(Guid workspaceId, CancellationToken ct);
    Task<List<TriggerExecution>> GetExecutionsAsync(Guid triggerId, int page, int pageSize, CancellationToken ct);
    Task ExecuteTriggersForRunAsync(Guid sourceWorkspaceId, Guid sourceRunId, CancellationToken ct);
    Task<bool> WouldCreateCycleAsync(Guid sourceWorkspaceId, Guid destinationWorkspaceId, CancellationToken ct);
}
```

### Frontend Components

#### SkeletonScreen Component

```typescript
interface SkeletonScreenProps {
  variant: 'card' | 'table' | 'detail' | 'custom';
  rows?: number;
  columns?: number;
  children?: React.ReactNode; // For custom variant
}
```

#### EmptyState Component

```typescript
interface EmptyStateProps {
  illustration?: 'workspace' | 'run' | 'variable' | 'trigger' | 'drift' | 'generic';
  heading: string;
  description: string;
  action?: {
    label: string;
    onClick: () => void;
  };
}
```

#### Breadcrumbs Component

```typescript
interface BreadcrumbSegment {
  label: string;
  href?: string; // If undefined, rendered as current page (no link)
}

interface BreadcrumbsProps {
  segments: BreadcrumbSegment[];
  maxLabelLength?: number; // Default 30, truncates with ellipsis + tooltip
}
```

#### Toast System

```typescript
interface ToastOptions {
  type: 'success' | 'error' | 'warning' | 'info';
  message: string;
  duration?: number; // Default 5000ms
  dismissible?: boolean; // Default true
}

// Hook
function useToast(): {
  showToast: (options: ToastOptions) => void;
  dismissAll: () => void;
};
```

## Data Models

### New Domain Entities

#### VariableSet

```csharp
// src/TerraformValidation.Domain/Entities/VariableSet.cs
public class VariableSet
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public string Scope { get; set; } = "workspace-specific"; // "global" or "workspace-specific"
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<VariableSetVariable> Variables { get; set; } = new();
    public List<VariableSetWorkspace> WorkspaceAssignments { get; set; } = new();
}
```

#### VariableSetVariable

```csharp
// src/TerraformValidation.Domain/Entities/VariableSetVariable.cs
public class VariableSetVariable
{
    public Guid Id { get; set; }
    public Guid VariableSetId { get; set; }
    public string Key { get; set; } = null!;
    public string Value { get; set; } = null!;
    public string? Description { get; set; }
    public string Category { get; set; } = "environment"; // "terraform" or "environment"
    public bool Sensitive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public VariableSet VariableSet { get; set; } = null!;
}
```

#### VariableSetWorkspace (Join Table)

```csharp
// src/TerraformValidation.Domain/Entities/VariableSetWorkspace.cs
public class VariableSetWorkspace
{
    public Guid VariableSetId { get; set; }
    public Guid WorkspaceId { get; set; }

    // Navigation
    public VariableSet VariableSet { get; set; } = null!;
}
```

#### DriftSchedule

```csharp
// src/TerraformValidation.Domain/Entities/DriftSchedule.cs
public class DriftSchedule
{
    public Guid WorkspaceId { get; set; }
    public bool Enabled { get; set; }
    public int IntervalHours { get; set; } = 24; // 1, 6, 12, or 24
    public DateTime? LastRunAt { get; set; }
    public DateTime? NextRunAt { get; set; }
}
```

#### DriftReport (Updated)

```csharp
// src/TerraformValidation.Domain/Entities/DriftReport.cs (updated)
public class DriftReport
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Status { get; set; } = null!; // "drifted", "clean", "error"
    public int TotalResources { get; set; }
    public int DriftCount { get; set; }
    public List<DriftedResource> DriftedResources { get; set; } = new();
    public DateTime DetectedAt { get; set; }
    public string? ErrorMessage { get; set; }
}
```

#### RunTrigger

```csharp
// src/TerraformValidation.Domain/Entities/RunTrigger.cs
public class RunTrigger
{
    public Guid Id { get; set; }
    public Guid SourceWorkspaceId { get; set; }
    public Guid DestinationWorkspaceId { get; set; }
    public Guid OrganizationId { get; set; }
    public string CreatedBy { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
}
```

#### TriggerExecution

```csharp
// src/TerraformValidation.Domain/Entities/TriggerExecution.cs
public class TriggerExecution
{
    public Guid Id { get; set; }
    public Guid TriggerId { get; set; }
    public Guid SourceRunId { get; set; }
    public Guid DestinationRunId { get; set; }
    public DateTime TriggeredAt { get; set; }
    public string Status { get; set; } = null!; // "triggered", "completed", "failed"
}
```

### Database Schema (EF Core Configurations)

#### VariableSetConfiguration

```csharp
builder.ToTable("variable_sets");
builder.HasKey(vs => vs.Id);
builder.Property(vs => vs.Id).HasColumnName("id");
builder.Property(vs => vs.OrganizationId).HasColumnName("organization_id");
builder.Property(vs => vs.Name).HasColumnName("name").HasMaxLength(200);
builder.Property(vs => vs.Description).HasColumnName("description").HasMaxLength(1000);
builder.Property(vs => vs.Scope).HasColumnName("scope").HasMaxLength(30);
builder.Property(vs => vs.CreatedAt).HasColumnName("created_at");
builder.Property(vs => vs.UpdatedAt).HasColumnName("updated_at");

builder.HasIndex(vs => new { vs.OrganizationId, vs.Name })
    .IsUnique()
    .HasDatabaseName("ix_variable_sets_org_name");

builder.HasMany(vs => vs.Variables)
    .WithOne(v => v.VariableSet)
    .HasForeignKey(v => v.VariableSetId)
    .OnDelete(DeleteBehavior.Cascade);

builder.HasMany(vs => vs.WorkspaceAssignments)
    .WithOne(a => a.VariableSet)
    .HasForeignKey(a => a.VariableSetId)
    .OnDelete(DeleteBehavior.Cascade);
```

#### RunTriggerConfiguration

```csharp
builder.ToTable("run_triggers");
builder.HasKey(rt => rt.Id);
builder.Property(rt => rt.Id).HasColumnName("id");
builder.Property(rt => rt.SourceWorkspaceId).HasColumnName("source_workspace_id");
builder.Property(rt => rt.DestinationWorkspaceId).HasColumnName("destination_workspace_id");
builder.Property(rt => rt.OrganizationId).HasColumnName("organization_id");
builder.Property(rt => rt.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
builder.Property(rt => rt.CreatedAt).HasColumnName("created_at");

builder.HasIndex(rt => new { rt.SourceWorkspaceId, rt.DestinationWorkspaceId })
    .IsUnique()
    .HasDatabaseName("ix_run_triggers_source_dest");

builder.HasIndex(rt => rt.SourceWorkspaceId)
    .HasDatabaseName("ix_run_triggers_source");

builder.HasIndex(rt => rt.DestinationWorkspaceId)
    .HasDatabaseName("ix_run_triggers_destination");
```

#### DriftScheduleConfiguration

```csharp
builder.ToTable("drift_schedules");
builder.HasKey(ds => ds.WorkspaceId);
builder.Property(ds => ds.WorkspaceId).HasColumnName("workspace_id");
builder.Property(ds => ds.Enabled).HasColumnName("enabled");
builder.Property(ds => ds.IntervalHours).HasColumnName("interval_hours");
builder.Property(ds => ds.LastRunAt).HasColumnName("last_run_at");
builder.Property(ds => ds.NextRunAt).HasColumnName("next_run_at");
```


## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Global variable sets are applicable to all workspaces

*For any* organization with a global-scoped variable set and any set of workspaces within that organization, querying the applicable variable sets for any workspace SHALL always include the global variable set, without requiring explicit workspace assignment.

**Validates: Requirements 1.2, 3.5**

### Property 2: Variable set update round-trip

*For any* valid variable set and any valid name/description update, persisting the update and then reading the variable set back SHALL return the updated name and description, with updatedAt strictly greater than the previous updatedAt.

**Validates: Requirements 1.4**

### Property 3: Cascade delete removes all related data

*For any* variable set with N variables and M workspace assignments, deleting the variable set SHALL result in zero variables and zero workspace assignments remaining for that set ID.

**Validates: Requirements 1.5**

### Property 4: Empty and whitespace names are rejected

*For any* string composed entirely of whitespace characters (including empty string), attempting to create a variable set with that name SHALL be rejected with a validation error, and no variable set SHALL be persisted.

**Validates: Requirements 1.6**

### Property 5: Variable persistence round-trip

*For any* valid variable set variable with a random key, value, category, and sensitive flag, adding it to a variable set and then reading it back SHALL return identical key, value, category, and sensitive values.

**Validates: Requirements 2.2, 2.3**

### Property 6: Sensitive variable masking in API responses

*For any* variable marked as sensitive with any non-empty value, all subsequent API read responses SHALL return "***" as the value, never the original plaintext value.

**Validates: Requirements 2.5**

### Property 7: Many-to-many assignment integrity

*For any* N variable sets and M workspaces, assigning all N sets to all M workspaces SHALL result in exactly N × M associations, and querying assignments for any single set SHALL return exactly M workspaces, and querying assignments for any single workspace SHALL return exactly N sets.

**Validates: Requirements 3.3, 3.4**

### Property 8: Applicable sets equals global union assigned

*For any* workspace with K explicitly assigned variable sets and G global variable sets in the organization, the list of applicable variable sets SHALL contain exactly K + G entries (the union of assigned and global sets).

**Validates: Requirements 3.6**

### Property 9: Variable merge precedence

*For any* workspace with a variable key K defined at workspace level with value W, and the same key K defined in a workspace-specific variable set with value S, and the same key K defined in a global variable set with value G, the merged result for key K SHALL be W. If the workspace-level variable is removed, the merged result SHALL be S. If both workspace and workspace-specific set variables are removed, the merged result SHALL be G.

**Validates: Requirements 4.1, 4.2, 4.3, 4.4**

### Property 10: Category-correct variable output

*For any* merged variable set, all variables with category "terraform" SHALL appear only in the TerraformVariables dictionary, and all variables with category "environment" SHALL appear only in the EnvironmentVariables dictionary, with no variable appearing in both.

**Validates: Requirements 4.5**

### Property 11: Audit sources completeness

*For any* run where variables are contributed by N distinct variable sets, the audit sources list SHALL contain at least N entries, one for each contributing variable set name.

**Validates: Requirements 4.6**

### Property 12: Invalid drift intervals are rejected

*For any* integer not in the set {1, 6, 12, 24}, attempting to configure drift detection with that interval SHALL be rejected with a validation error, and the drift schedule SHALL remain unchanged.

**Validates: Requirements 5.5**

### Property 13: Drift status correctly reflects plan output

*For any* drift check execution, if the plan output contains resource changes (adds, updates, or destroys with count > 0), the resulting drift status SHALL be "drifted" and driftCount SHALL equal the number of changed resources. If the plan output contains zero changes, the resulting drift status SHALL be "clean" and driftCount SHALL be 0.

**Validates: Requirements 6.2, 6.3**

### Property 14: Schedule timestamps always updated after execution

*For any* drift check execution regardless of outcome (drifted, clean, or error), the drift schedule's lastRunAt SHALL be updated to the execution time, and nextRunAt SHALL be set to lastRunAt + intervalHours.

**Validates: Requirements 6.8**

### Property 15: Cycle detection prevents circular dependencies

*For any* directed graph of workspace triggers, if adding an edge from workspace A to workspace B would create a cycle (a path from B back to A), the creation SHALL be rejected with a validation error describing the cycle path.

**Validates: Requirements 8.7**

### Property 16: Trigger listing correctness

*For any* workspace W with S outgoing triggers (W is source) and D incoming triggers (W is destination), the list endpoint SHALL return exactly S + D triggers, with S entries having W as sourceWorkspaceId and D entries having W as destinationWorkspaceId.

**Validates: Requirements 8.6**

### Property 17: All destinations triggered on successful apply

*For any* source workspace with N configured run triggers, when a run completes with apply status "success", exactly N plan-only runs SHALL be initiated — one for each distinct destination workspace.

**Validates: Requirements 9.1**

### Property 18: Triggered run initiatedBy format

*For any* triggered run resulting from a source workspace ID and source run ID, the initiatedBy field SHALL exactly equal the string "run-trigger:{sourceWorkspaceId}:{sourceRunId}".

**Validates: Requirements 9.2**

### Property 19: Source workspace isolation on destination failure

*For any* trigger execution where the destination workspace plan fails, the source workspace's run status SHALL remain "success" (unchanged from its completed state).

**Validates: Requirements 9.5**

### Property 20: Breadcrumb segments are links except the last

*For any* breadcrumb segment array with N ≥ 1 segments, the first N-1 segments SHALL be rendered as clickable links (anchor elements), and the Nth segment SHALL be rendered as plain text (not a link).

**Validates: Requirements 14.2**

### Property 21: Long breadcrumb names are truncated with tooltip

*For any* breadcrumb segment label longer than 30 characters, the rendered text SHALL be truncated to 30 characters followed by an ellipsis ("…"), and the full original label SHALL be available in a tooltip attribute.

**Validates: Requirements 14.6**

### Property 22: 4xx errors display API error message

*For any* API response with a 4xx status code and a non-empty error message body, the displayed toast notification SHALL contain the error message text from the response body.

**Validates: Requirements 15.1**

### Property 23: 5xx errors display generic message

*For any* API response with a 5xx status code (500, 502, 503, etc.), the displayed toast notification SHALL contain exactly "Something went wrong. Please try again." regardless of the response body content.

**Validates: Requirements 15.2**

## Error Handling

### Backend Error Handling

| Scenario | Response | HTTP Status |
|----------|----------|-------------|
| Variable set name empty/whitespace | `{ "error": "Name is required" }` | 400 |
| Variable set name duplicate in org | `{ "error": "A variable set with this name already exists" }` | 409 |
| Variable key duplicate in set | `{ "error": "A variable with this key already exists in the set" }` | 409 |
| Invalid drift interval | `{ "error": "Interval must be 1, 6, 12, or 24 hours" }` | 400 |
| Run trigger self-reference | `{ "error": "Source and destination cannot be the same workspace" }` | 400 |
| Run trigger duplicate pair | `{ "error": "A trigger already exists for this source-destination pair" }` | 409 |
| Run trigger circular dependency | `{ "error": "Creating this trigger would create a cycle: A → B → C → A" }` | 400 |
| Run trigger cross-org | `{ "error": "Both workspaces must belong to the same organization" }` | 400 |
| Entity not found | `{ "error": "Resource not found" }` | 404 |
| Unauthorized | `{ "error": "Authentication required" }` | 401 |
| Forbidden (insufficient role) | `{ "error": "Insufficient permissions" }` | 403 |
| Drift check execution failure | Log error, mark as "error" status, schedule next check | N/A (background) |
| Trigger destination locked | Queue the run, execute when unlocked | N/A (async) |

### Frontend Error Handling

- **4xx errors**: Extract error message from response body, display in toast notification
- **5xx errors**: Display generic "Something went wrong. Please try again." toast
- **Network timeout (30s)**: Display "Request timed out. Please try again." toast
- **Form validation**: Display inline errors below fields, preserve user input
- **Loading failures**: Replace skeleton screen with error state + "Retry" button
- **Optimistic updates**: Revert on failure, show error toast

### Drift Detection Error Recovery

- If a drift check fails (Terraform error), the system marks the check as "error" status
- The next scheduled check proceeds at the normal interval (no exponential backoff)
- Error details are stored in the DriftReport.ErrorMessage field for debugging
- Users can manually trigger a "Check Now" to retry immediately

### Run Trigger Error Isolation

- A failed triggered plan on a destination workspace does NOT affect the source workspace
- Notifications are sent to destination workspace users only
- The trigger execution record captures the failure status for audit

## Testing Strategy

### Property-Based Testing

This feature is well-suited for property-based testing, particularly for:
- Variable merge precedence logic (pure function with clear input/output)
- Cycle detection algorithm (graph algorithm with universal properties)
- Drift status determination (deterministic mapping from plan output to status)
- Breadcrumb truncation logic (string transformation)
- Toast error classification (status code → message mapping)

**Library**: [FsCheck](https://fscheck.github.io/FsCheck/) for .NET backend, [fast-check](https://fast-check.dev/) for TypeScript frontend

**Configuration**: Minimum 100 iterations per property test

**Tag format**: `Feature: terraform-cloud-parity, Property {number}: {property_text}`

### Unit Tests (Example-Based)

- Variable set CRUD operations (create, read, update, delete)
- Workspace assignment/unassignment
- Drift schedule enable/disable/interval change
- Run trigger creation validation (self-reference, cross-org, duplicate)
- Skeleton screen rendering for each page variant
- Empty state rendering with various prop combinations
- Toast auto-dismiss timing

### Integration Tests

- Full API endpoint tests for all variable set, drift, and run trigger endpoints
- Authentication/authorization checks (401/403 responses)
- Drift detection end-to-end with mocked execution engine
- Run trigger execution flow with mocked PipelineOrchestrator
- Webhook dispatch on drift detection
- Notification creation on drift/trigger events

### Frontend Component Tests

- SkeletonScreen renders correct number of placeholder elements per variant
- EmptyState renders heading, description, and optional action button
- Breadcrumbs renders correct links and truncation
- VariableSetForm validates required fields
- DriftPanel displays correct status indicators
- RunTriggersPanel shows source/destination grouping
