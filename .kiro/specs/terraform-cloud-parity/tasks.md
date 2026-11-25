# Implementation Plan: Terraform Cloud Parity

## Overview

This plan implements four feature areas — Variable Sets, Drift Detection, Run Triggers, and UI Polish — following the existing project patterns: EF Core domain entities, service classes with DI, API controllers, and a React + TypeScript frontend with React Query and CSS Modules. Tasks are organized by feature area with backend-first ordering so that API endpoints are available before frontend integration.

## Tasks

- [x] 1. Variable Sets — Domain and Persistence
  - [x] 1.1 Create VariableSet, VariableSetVariable, and VariableSetWorkspace domain entities
    - Create `src/TerraformValidation.Domain/Entities/VariableSet.cs` with Id, OrganizationId, Name, Description, Scope, CreatedAt, UpdatedAt, and navigation properties
    - Create `src/TerraformValidation.Domain/Entities/VariableSetVariable.cs` with Id, VariableSetId, Key, Value, Description, Category, Sensitive, CreatedAt, UpdatedAt
    - Create `src/TerraformValidation.Domain/Entities/VariableSetWorkspace.cs` as the join table with VariableSetId and WorkspaceId
    - _Requirements: 1.1, 2.1_

  - [x] 1.2 Create EF Core configurations for Variable Set entities
    - Create `src/TerraformValidation.Infrastructure/Persistence/Configurations/VariableSetConfiguration.cs` with table "variable_sets", unique index on (OrganizationId, Name), cascade deletes for Variables and WorkspaceAssignments
    - Create `src/TerraformValidation.Infrastructure/Persistence/Configurations/VariableSetVariableConfiguration.cs` with table "variable_set_variables", unique index on (VariableSetId, Key)
    - Create `src/TerraformValidation.Infrastructure/Persistence/Configurations/VariableSetWorkspaceConfiguration.cs` with table "variable_set_workspaces", composite key (VariableSetId, WorkspaceId)
    - Register DbSets in the existing AppDbContext
    - _Requirements: 1.1, 2.1, 3.1_

  - [x] 1.3 Create EF Core migration for Variable Set tables
    - Generate migration adding variable_sets, variable_set_variables, and variable_set_workspaces tables with all indexes and foreign keys
    - _Requirements: 1.1, 2.1, 3.1_

- [x] 2. Variable Sets — Service and API
  - [x] 2.1 Implement IVariableSetService and VariableSetService
    - Create `src/TerraformValidation.Infrastructure/Services/VariableSetService.cs` implementing full CRUD for variable sets, variables within sets, and workspace assignments
    - Validate empty/whitespace names (return 400), duplicate names within org (return 409), duplicate keys within set (return 409)
    - Mask sensitive variable values with "***" on read operations
    - Handle scope logic: global sets apply to all workspaces without explicit assignment
    - Register service in DI container
    - _Requirements: 1.1–1.7, 2.1–2.7, 3.1–3.6_

  - [ ]* 2.2 Write property tests for VariableSetService
    - **Property 2: Variable set update round-trip** — update name/description, read back, verify updatedAt is strictly greater
    - **Property 3: Cascade delete removes all related data** — create set with N variables and M assignments, delete, verify zero remain
    - **Property 4: Empty and whitespace names are rejected** — generate whitespace-only strings, verify rejection
    - **Property 5: Variable persistence round-trip** — add variable with random key/value/category/sensitive, read back, verify identical
    - **Property 6: Sensitive variable masking in API responses** — mark variable sensitive, verify all reads return "***"
    - **Validates: Requirements 1.4, 1.5, 1.6, 2.2, 2.3, 2.5**

  - [x] 2.3 Implement IVariableMerger and VariableMerger
    - Create `src/TerraformValidation.Infrastructure/Services/VariableMerger.cs` implementing MergeForRunAsync
    - Collect workspace variables, workspace-specific set variables (alpha order by set name), global set variables (alpha order by set name)
    - Apply precedence: workspace > workspace-specific sets > global sets
    - Separate merged results into TerraformVariables and EnvironmentVariables dictionaries
    - Build audit sources list recording which set contributed each variable
    - _Requirements: 4.1–4.6_

  - [ ]* 2.4 Write property tests for VariableMerger
    - **Property 9: Variable merge precedence** — workspace value wins over set value wins over global value
    - **Property 10: Category-correct variable output** — terraform vars only in TerraformVariables, environment vars only in EnvironmentVariables
    - **Property 11: Audit sources completeness** — N contributing sets produce at least N audit entries
    - **Validates: Requirements 4.1–4.6**

  - [x] 2.5 Integrate VariableMerger into PipelineOrchestrator
    - Modify `src/TerraformValidation.Infrastructure/Services/PipelineOrchestrator.cs` to call VariableMerger.MergeForRunAsync before execution
    - Pass merged TerraformVariables and EnvironmentVariables to the execution engine
    - _Requirements: 4.5_

  - [x] 2.6 Create VariableSetsController with all REST endpoints
    - Create `src/TerraformValidation.Api/Controllers/VariableSetsController.cs`
    - Implement GET /api/v1/variable-sets (list by org), POST /api/v1/variable-sets (create), GET /api/v1/variable-sets/{id} (get with variables and assignments), PUT /api/v1/variable-sets/{id} (update), DELETE /api/v1/variable-sets/{id} (delete)
    - Implement POST /api/v1/variable-sets/{id}/variables, PUT /api/v1/variable-sets/{id}/variables/{varId}, DELETE /api/v1/variable-sets/{id}/variables/{varId}
    - Implement POST /api/v1/variable-sets/{id}/workspaces, DELETE /api/v1/variable-sets/{id}/workspaces/{workspaceId}
    - Add authorization checks: require admin or operator role, return 401/403 as appropriate
    - _Requirements: 16.1–16.12_

  - [ ]* 2.7 Write unit tests for VariableSetsController
    - Test CRUD operations return correct status codes
    - Test authorization returns 401 for unauthenticated, 403 for insufficient role
    - Test validation errors return 400 with descriptive messages
    - Test conflict errors return 409
    - _Requirements: 16.1–16.12_

- [x] 3. Checkpoint — Variable Sets backend complete
  - Ensure all tests pass, ask the user if questions arise.

- [x] 4. Drift Detection — Domain and Persistence
  - [x] 4.1 Create DriftSchedule and update DriftReport domain entities
    - Create `src/TerraformValidation.Domain/Entities/DriftSchedule.cs` with WorkspaceId, Enabled, IntervalHours, LastRunAt, NextRunAt
    - Update `src/TerraformValidation.Domain/Entities/DriftReport.cs` to include TotalResources, DriftCount, DriftedResources list, ErrorMessage, and DetectedAt
    - Create `src/TerraformValidation.Domain/Entities/DriftedResource.cs` value object with Address, ChangeType, and AttributeDetails
    - _Requirements: 5.1, 6.4_

  - [x] 4.2 Create EF Core configurations for Drift entities
    - Create `src/TerraformValidation.Infrastructure/Persistence/Configurations/DriftScheduleConfiguration.cs` with table "drift_schedules", primary key on WorkspaceId
    - Update or create DriftReport configuration with table "drift_reports", index on WorkspaceId, JSON column for DriftedResources
    - Register DbSets in AppDbContext
    - _Requirements: 5.1, 6.4_

  - [x] 4.3 Create EF Core migration for Drift Detection tables
    - Generate migration adding drift_schedules table and updating drift_reports table
    - _Requirements: 5.1, 6.4_

- [x] 5. Drift Detection — Service and API
  - [x] 5.1 Implement IDriftDetector and DriftDetector service
    - Create `src/TerraformValidation.Infrastructure/Services/DriftDetector.cs`
    - Implement GetScheduleAsync, UpdateScheduleAsync (validate interval in {1,6,12,24}), TriggerCheckAsync, GetReportsAsync, GetReportAsync
    - Implement ExecuteScheduledChecksAsync: query due schedules, acquire Redis distributed lock, execute refresh-only plan via ExecutionEngine, create DriftReport, update schedule timestamps
    - On drift detected: send notification via NotificationService, fire webhook with event "workspace:drift_detected"
    - On error: log, mark status "error", schedule next check normally
    - _Requirements: 5.1–5.6, 6.1–6.8_

  - [ ]* 5.2 Write property tests for DriftDetector
    - **Property 12: Invalid drift intervals are rejected** — generate integers not in {1,6,12,24}, verify rejection
    - **Property 13: Drift status correctly reflects plan output** — changes > 0 → "drifted" with correct count; changes = 0 → "clean"
    - **Property 14: Schedule timestamps always updated after execution** — regardless of outcome, lastRunAt updated and nextRunAt = lastRunAt + interval
    - **Validates: Requirements 5.5, 6.2, 6.3, 6.8**

  - [x] 5.3 Implement DriftDetection background hosted service
    - Create `src/TerraformValidation.Infrastructure/Services/DriftDetectionBackgroundService.cs` as an IHostedService
    - Periodically (every minute) check for due drift schedules and call DriftDetector.ExecuteScheduledChecksAsync
    - Use Redis distributed lock to prevent duplicate execution in multi-instance deployments
    - Register in DI/startup
    - _Requirements: 6.1, 6.8_

  - [x] 5.4 Create DriftController with REST endpoints
    - Create `src/TerraformValidation.Api/Controllers/DriftController.cs`
    - Implement GET /api/v1/workspaces/{id}/drift-schedule, PUT /api/v1/workspaces/{id}/drift-schedule, POST /api/v1/workspaces/{id}/drift-check
    - Implement GET /api/v1/workspaces/{id}/drift-reports (paginated), GET /api/v1/workspaces/{id}/drift-reports/{reportId}
    - Add authorization checks: return 401 for unauthenticated
    - _Requirements: 17.1–17.6_

  - [ ]* 5.5 Write unit tests for DriftController
    - Test schedule CRUD returns correct responses
    - Test immediate drift check triggers execution
    - Test paginated reports endpoint
    - Test 401 for unauthenticated requests
    - _Requirements: 17.1–17.6_

- [x] 6. Checkpoint — Drift Detection backend complete
  - Ensure all tests pass, ask the user if questions arise.

- [x] 7. Run Triggers — Domain and Persistence
  - [x] 7.1 Create RunTrigger and TriggerExecution domain entities
    - Create `src/TerraformValidation.Domain/Entities/RunTrigger.cs` with Id, SourceWorkspaceId, DestinationWorkspaceId, OrganizationId, CreatedBy, CreatedAt
    - Create `src/TerraformValidation.Domain/Entities/TriggerExecution.cs` with Id, TriggerId, SourceRunId, DestinationRunId, TriggeredAt, Status
    - _Requirements: 8.1, 9.6_

  - [x] 7.2 Create EF Core configurations for Run Trigger entities
    - Create `src/TerraformValidation.Infrastructure/Persistence/Configurations/RunTriggerConfiguration.cs` with table "run_triggers", unique index on (SourceWorkspaceId, DestinationWorkspaceId), indexes on source and destination
    - Create `src/TerraformValidation.Infrastructure/Persistence/Configurations/TriggerExecutionConfiguration.cs` with table "trigger_executions", index on TriggerId
    - Register DbSets in AppDbContext
    - _Requirements: 8.1, 9.6_

  - [x] 7.3 Create EF Core migration for Run Trigger tables
    - Generate migration adding run_triggers and trigger_executions tables
    - _Requirements: 8.1, 9.6_

- [x] 8. Run Triggers — Service and API
  - [x] 8.1 Implement IRunTriggerService and RunTriggerService with cycle detection
    - Create `src/TerraformValidation.Infrastructure/Services/RunTriggerService.cs`
    - Implement CreateAsync with validations: same org, not self-referencing, no duplicate pair, no circular dependency (DFS cycle detection)
    - Implement DeleteAsync, GetByWorkspaceAsync (returns triggers where workspace is source OR destination), GetExecutionsAsync (paginated)
    - Implement ExecuteTriggersForRunAsync: query all triggers for source workspace, initiate plan-only runs on destinations concurrently, record TriggerExecution entries
    - Set initiatedBy to "run-trigger:{sourceWorkspaceId}:{sourceRunId}" on triggered runs
    - If destination is locked, queue the run for later execution
    - On destination failure, notify destination workspace users but do not affect source run
    - _Requirements: 8.1–8.7, 9.1–9.6_

  - [ ]* 8.2 Write property tests for RunTriggerService
    - **Property 15: Cycle detection prevents circular dependencies** — generate DAGs, add cycle-creating edge, verify rejection with cycle path
    - **Property 16: Trigger listing correctness** — workspace with S outgoing and D incoming triggers returns exactly S+D entries
    - **Property 17: All destinations triggered on successful apply** — N triggers produce exactly N plan-only runs
    - **Property 18: Triggered run initiatedBy format** — verify exact string format "run-trigger:{sourceWorkspaceId}:{sourceRunId}"
    - **Property 19: Source workspace isolation on destination failure** — source run status remains "success" after destination failure
    - **Validates: Requirements 8.6, 8.7, 9.1, 9.2, 9.5**

  - [x] 8.3 Integrate RunTriggerService into PipelineOrchestrator
    - Modify `src/TerraformValidation.Infrastructure/Services/PipelineOrchestrator.cs` to call RunTriggerService.ExecuteTriggersForRunAsync after a successful apply completes
    - _Requirements: 9.1_

  - [x] 8.4 Create RunTriggersController with REST endpoints
    - Create `src/TerraformValidation.Api/Controllers/RunTriggersController.cs`
    - Implement GET /api/v1/workspaces/{id}/run-triggers, POST /api/v1/run-triggers, DELETE /api/v1/run-triggers/{id}
    - Implement GET /api/v1/run-triggers/{id}/executions (paginated)
    - Add authorization checks: require admin or operator for create/delete, return 401/403
    - _Requirements: 18.1–18.6_

  - [ ]* 8.5 Write unit tests for RunTriggersController
    - Test CRUD operations and validation error responses
    - Test cycle detection returns 400 with cycle description
    - Test authorization returns 401/403
    - _Requirements: 18.1–18.6_

- [x] 9. Checkpoint — Run Triggers backend complete
  - Ensure all tests pass, ask the user if questions arise.

- [x] 10. UI Polish — Common Components
  - [x] 10.1 Create SkeletonScreen component with variants
    - Create `packages/frontend/src/components/common/SkeletonScreen.tsx` and `SkeletonScreen.module.css`
    - Implement variants: 'card' (placeholder cards), 'table' (placeholder rows with columns), 'detail' (placeholder blocks), 'custom' (children)
    - Add subtle pulse animation via CSS
    - Accept rows and columns props for table variant
    - _Requirements: 12.1–12.4_

  - [x] 10.2 Update EmptyState component with illustration support
    - Update `packages/frontend/src/components/common/EmptyState.tsx` and `EmptyState.module.css`
    - Add illustration prop supporting: 'workspace', 'run', 'variable', 'trigger', 'drift', 'generic'
    - Ensure heading, description, and optional action button props are supported
    - _Requirements: 13.1–13.6_

  - [x] 10.3 Create Breadcrumbs component
    - Create `packages/frontend/src/components/common/Breadcrumbs.tsx` and `Breadcrumbs.module.css`
    - Accept segments array with label and optional href
    - Render all segments except last as clickable links
    - Truncate labels longer than maxLabelLength (default 30) with ellipsis and tooltip showing full text
    - _Requirements: 14.1–14.6_

  - [ ]* 10.4 Write property tests for Breadcrumbs component (fast-check)
    - **Property 20: Breadcrumb segments are links except the last** — N segments → first N-1 are anchor elements, Nth is plain text
    - **Property 21: Long breadcrumb names are truncated with tooltip** — labels > 30 chars are truncated with "…" and tooltip has full label
    - **Validates: Requirements 14.2, 14.6**

  - [x] 10.5 Create useToast hook and enhance Toast component
    - Create `packages/frontend/src/hooks/useToast.ts` with showToast(options) and dismissAll()
    - Update `packages/frontend/src/components/common/Toast.tsx` to support type (success/error/warning/info), auto-dismiss after 5s, manual close button
    - Create a ToastProvider context to manage toast state globally
    - _Requirements: 15.1–15.4_

  - [ ]* 10.6 Write property tests for Toast error classification (fast-check)
    - **Property 22: 4xx errors display API error message** — any 4xx status with message body → toast shows that message
    - **Property 23: 5xx errors display generic message** — any 5xx status → toast shows "Something went wrong. Please try again."
    - **Validates: Requirements 15.1, 15.2**

- [x] 11. UI Polish — Integration into existing pages
  - [x] 11.1 Add Breadcrumbs to all pages with correct hierarchy
    - Add Breadcrumbs component to workspace list, workspace detail, run detail, and organization settings pages
    - Wire segments: Org > Workspaces > {Name} > Runs > {RunId short} as appropriate per page
    - _Requirements: 14.1, 14.3, 14.4, 14.5_

  - [x] 11.2 Add SkeletonScreen loading states to existing pages
    - Replace spinner/loading indicators on workspace list page with 'card' variant skeleton
    - Add 'detail' variant skeleton to run detail page
    - Add 'table' variant skeleton to teams, members, policy sets list pages
    - Add error state with "Retry" button when loading fails
    - _Requirements: 12.1–12.5_

  - [x] 11.3 Add EmptyState components to existing list pages
    - Add empty state to workspace list ("Create Workspace" CTA)
    - Add empty state to runs list (explain how to trigger a run)
    - _Requirements: 13.1, 13.2_

  - [x] 11.4 Integrate useToast for API error/success feedback
    - Wrap API client calls to intercept 4xx/5xx responses and show appropriate toasts
    - Add success toasts to existing create/update/delete operations across the app
    - Add 30-second timeout handling with timeout toast message
    - Add inline form validation error display (preserve user input on failure)
    - _Requirements: 15.1–15.6_

- [x] 12. Checkpoint — UI Polish complete
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 13. Variable Sets — Frontend
  - [x] 13.1 Add Variable Sets API client functions
    - Add to `packages/frontend/src/api/client.ts`: listVariableSets, createVariableSet, getVariableSet, updateVariableSet, deleteVariableSet, addVariable, updateVariable, removeVariable, assignWorkspace, unassignWorkspace
    - _Requirements: 16.1–16.10_

  - [x] 13.2 Create useVariableSets hook with React Query
    - Create `packages/frontend/src/hooks/useVariableSets.ts`
    - Implement queries for list and detail, mutations for create/update/delete with cache invalidation
    - Include variable and workspace assignment mutations
    - _Requirements: 11.1–11.7_

  - [ ] 13.3 Create VariableSetsPage with list view
    - Create `packages/frontend/src/pages/VariableSetsPage.tsx` and `VariableSetsPage.module.css`
    - Display all variable sets with name, description, scope, variable count, workspace count
    - Add "Create Variable Set" button
    - Integrate SkeletonScreen (table variant) for loading state
    - Integrate EmptyState with 'variable' illustration and "Create Variable Set" CTA when list is empty
    - Restrict access to admin/operator role
    - _Requirements: 11.1–11.3, 13.3_

  - [x] 13.4 Create VariableSetDetailPage with variable and assignment management
    - Create `packages/frontend/src/pages/VariableSetDetailPage.tsx` and `VariableSetDetailPage.module.css`
    - Display all variables with key, category, sensitive indicator, edit/delete controls
    - Provide inline editing for variable values and "Add Variable" form
    - For workspace-specific scope: show workspace assignment multi-select picker
    - Add delete confirmation modal explaining cascade behavior
    - _Requirements: 11.4–11.7_

  - [x] 13.5 Add Variable Sets navigation to organization settings
    - Add "Variable Sets" link/tab to the organization settings page navigation
    - Wire routing to VariableSetsPage
    - _Requirements: 11.1_

- [ ] 14. Drift Detection — Frontend
  - [x] 14.1 Add Drift Detection API client functions
    - Add to `packages/frontend/src/api/client.ts`: getDriftSchedule, updateDriftSchedule, triggerDriftCheck, listDriftReports, getDriftReport
    - _Requirements: 17.1–17.5_

  - [x] 14.2 Create useDrift hook with React Query
    - Create `packages/frontend/src/hooks/useDrift.ts`
    - Implement queries for schedule and reports, mutations for update schedule and trigger check with cache invalidation
    - _Requirements: 7.1–7.6_

  - [x] 14.3 Create DriftPanel component for workspace detail page
    - Create `packages/frontend/src/components/workspace/DriftPanel.tsx` and `DriftPanel.module.css`
    - Display drift status indicator: "clean" (green), "drifted" (amber/warning), "unknown" (gray)
    - Show warning banner when drifted with timestamp and link to report
    - Display "Drift History" section with recent reports (date, status, drift count)
    - Show drifted resource details when a report is clicked (address, change type)
    - Add "Check Now" button to trigger immediate drift check
    - Integrate EmptyState with 'drift' illustration when no drift history exists
    - _Requirements: 7.1–7.6, 13.5_

  - [ ] 14.4 Add drift detection settings to workspace settings page
    - Add "Drift Detection" section to workspace settings
    - Provide toggle to enable/disable drift detection
    - Provide interval selector (1h, 6h, 12h, 24h dropdown)
    - _Requirements: 7.3_

- [ ] 15. Run Triggers — Frontend
  - [x] 15.1 Add Run Triggers API client functions
    - Add to `packages/frontend/src/api/client.ts`: getRunTriggers, createRunTrigger, deleteRunTrigger, getRunTriggerExecutions
    - _Requirements: 18.1–18.4_

  - [x] 15.2 Create useRunTriggers hook with React Query
    - Create `packages/frontend/src/hooks/useRunTriggers.ts`
    - Implement queries for triggers and executions, mutations for create/delete with cache invalidation
    - _Requirements: 10.1–10.6_

  - [ ] 15.3 Create RunTriggersPanel component for workspace settings
    - Create `packages/frontend/src/components/workspace/RunTriggersPanel.tsx` and `RunTriggersPanel.module.css`
    - Display "This workspace triggers:" section with destination workspace names
    - Display "Triggered by:" section with source workspace names
    - Add "Add Trigger" button with workspace selector for choosing destination
    - Add "Remove" button with confirmation prompt on each trigger
    - Restrict to admin/operator role
    - Integrate EmptyState with 'trigger' illustration and "Configure Trigger" CTA when empty
    - _Requirements: 10.1–10.6, 13.4_

  - [x] 15.4 Add Run Triggers section to workspace settings page
    - Integrate RunTriggersPanel into the existing workspace settings page
    - _Requirements: 10.1_

- [x] 16. Final Checkpoint — All features integrated
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation after each feature area
- Property tests validate universal correctness properties from the design document using FsCheck (.NET) and fast-check (TypeScript)
- Unit tests validate specific examples and edge cases
- Backend tasks are ordered before frontend tasks so API endpoints are available for integration
- The VariableMerger and RunTriggerService integrate into the existing PipelineOrchestrator

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1", "4.1", "7.1", "10.1", "10.2", "10.3", "10.5"] },
    { "id": 1, "tasks": ["1.2", "4.2", "7.2", "10.4", "10.6"] },
    { "id": 2, "tasks": ["1.3", "4.3", "7.3"] },
    { "id": 3, "tasks": ["2.1", "5.1", "8.1"] },
    { "id": 4, "tasks": ["2.2", "2.3", "5.2", "5.3", "8.2"] },
    { "id": 5, "tasks": ["2.4", "2.5", "5.4", "8.3", "8.4"] },
    { "id": 6, "tasks": ["2.6", "5.5", "8.5"] },
    { "id": 7, "tasks": ["2.7", "11.1", "11.2", "11.3", "11.4"] },
    { "id": 8, "tasks": ["13.1", "14.1", "15.1"] },
    { "id": 9, "tasks": ["13.2", "14.2", "15.2"] },
    { "id": 10, "tasks": ["13.3", "13.5", "14.3", "14.4", "15.3", "15.4"] },
    { "id": 11, "tasks": ["13.4"] }
  ]
}
```
