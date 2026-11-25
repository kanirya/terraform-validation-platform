# Implementation Plan: Local Workspace Creation

## Overview

Add local filesystem workspace creation to the existing .NET backend and React frontend. The backend gains a WorkspaceEntity, filesystem browsing API, workspace CRUD, validation, and execution engine integration. The frontend gains a multi-step workspace creation wizard with folder/file pickers and updated workspace list/detail pages backed by the new API.

## Tasks

- [-] 1. Domain layer — WorkspaceEntity and repository interface
  - [-] 1.1 Create `WorkspaceEntity` class in `src/TerraformValidation.Domain/Entities/`
    - Fields: `Id` (Guid), `Name` (string), `TerraformDirectoryPath` (string), `TfvarsFilePath` (string), `EnvironmentName` (string), `CreatedAt` (DateTime), `UpdatedAt` (DateTime)
    - Follow the existing `Run` entity pattern
    - _Requirements: 2.2, 2.7_
  - [ ] 1.2 Create `IWorkspaceRepository` interface in `src/TerraformValidation.Domain/Interfaces/`
    - Methods: `AddAsync`, `GetByIdAsync`, `GetAllAsync(environmentFilter?)`, `UpdateAsync`, `DeleteAsync`, `ExistsByNameAsync`
    - _Requirements: 2.1, 2.3, 2.4, 2.5, 2.6_

- [ ] 2. Application layer — service interfaces, DTOs, and configuration
  - [ ] 2.1 Create workspace DTOs in `src/TerraformValidation.Application/DTOs/`
    - `CreateWorkspaceRequest` (Name, TerraformDirectoryPath, TfvarsFilePath, EnvironmentName)
    - `UpdateWorkspaceRequest` (TerraformDirectoryPath, TfvarsFilePath, EnvironmentName)
    - `WorkspaceResponse` (all fields including Id, timestamps)
    - `FilesystemEntryDto` (Name, FullPath, Type enum dir/file, SizeBytes)
    - `BrowseRequest` / `BrowseResponse`
    - `ValidationErrorDto`
    - _Requirements: 1.6, 2.2, 3.1, 3.8_
  - [ ] 2.2 Create `IWorkspaceService` interface in `src/TerraformValidation.Application/Interfaces/`
    - Methods: `CreateAsync`, `GetByIdAsync`, `ListAsync(environmentFilter?)`, `UpdateAsync`, `DeleteAsync`, `TriggerRunAsync`
    - _Requirements: 3.1, 6.6, 7.1_
  - [ ] 2.3 Create `IFilesystemBrowser` interface in `src/TerraformValidation.Application/Interfaces/`
    - Method: `BrowseAsync(path?, extensionFilter?)` returning list of `FilesystemEntryDto`
    - _Requirements: 1.1, 1.2_
  - [ ] 2.4 Create `IWorkspaceValidator` interface in `src/TerraformValidation.Application/Interfaces/`
    - Method: `ValidateAsync(CreateWorkspaceRequest)` returning list of validation errors
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.6, 5.7, 5.8_
  - [ ] 2.5 Add `WorkspaceConfig` options class with `AllowedRoots` (string array) in `src/TerraformValidation.Application/Configuration/`
    - Bind to `Platform:Workspace` config section
    - _Requirements: 1.3, 1.4_

- [ ] 3. Checkpoint — Ensure domain and application layer interfaces compile
  - Ensure all projects build successfully, ask the user if questions arise.

- [ ] 4. Infrastructure — EF Core persistence for WorkspaceEntity
  - [ ] 4.1 Create `WorkspaceConfiguration` in `src/TerraformValidation.Infrastructure/Persistence/Configurations/`
    - Map to `workspaces` table following the `RunConfiguration` pattern
    - Add unique index on `Name` column
    - _Requirements: 2.1, 2.7_
  - [ ] 4.2 Add `DbSet<WorkspaceEntity> Workspaces` to `PlatformDbContext`
    - _Requirements: 2.1_
  - [ ] 4.3 Create EF Core migration for the `workspaces` table
    - _Requirements: 2.1_
  - [ ] 4.4 Create `WorkspaceRepository` in `src/TerraformValidation.Infrastructure/Persistence/Repositories/`
    - Implement `IWorkspaceRepository` using `PlatformDbContext`
    - Support optional environment name filtering on `GetAllAsync`
    - _Requirements: 2.1, 2.3, 2.4, 2.5, 2.6_

- [ ] 5. Infrastructure — FilesystemBrowser service
  - [ ] 5.1 Implement `FilesystemBrowser` in `src/TerraformValidation.Infrastructure/Services/`
    - List directories and files at a given path
    - Apply extension filter when provided, always include subdirectories
    - Default to first AllowedRoot when path is omitted
    - Return entry name, full path, type (directory/file), and size in bytes for files
    - _Requirements: 1.1, 1.2, 1.3, 1.6_
  - [ ] 5.2 Add path security checks to `FilesystemBrowser`
    - Reject paths outside all configured AllowedRoots with a descriptive error
    - Do not follow symbolic links that resolve outside AllowedRoots
    - Return 404-style error for non-existent paths
    - _Requirements: 1.4, 1.5, 1.7_

- [ ] 6. Infrastructure — WorkspaceValidator service
  - [ ] 6.1 Implement `WorkspaceValidator` in `src/TerraformValidation.Infrastructure/Services/`
    - Verify Terraform directory exists and is a directory
    - Verify directory contains at least one `.tf` file
    - Verify tfvars file exists and has `.tfvars.json` extension
    - Verify tfvars file contains valid JSON (include parse error in message on failure)
    - Verify workspace name is unique via `IWorkspaceRepository.ExistsByNameAsync`
    - Verify workspace name matches pattern: alphanumeric, hyphens, underscores, 1–128 chars
    - Collect all errors and return together
    - _Requirements: 3.2, 3.3, 3.4, 3.5, 3.6, 5.1, 5.2, 5.3, 5.4, 5.5, 5.6, 5.7, 5.8_

- [ ] 7. Infrastructure — WorkspaceService
  - [ ] 7.1 Implement `WorkspaceService` in `src/TerraformValidation.Infrastructure/Services/`
    - `CreateAsync`: validate via `IWorkspaceValidator`, persist via `IWorkspaceRepository`, return 201 with created entity
    - `ListAsync`: delegate to repository with optional environment filter
    - `GetByIdAsync`: return workspace or 404
    - `UpdateAsync`: update fields and `UpdatedAt` timestamp
    - `DeleteAsync`: remove workspace or 404
    - Return all validation errors as a list on failure (HTTP 400)
    - _Requirements: 3.1, 3.7, 3.8, 7.1_
  - [ ] 7.2 Add `TriggerRunAsync` to `WorkspaceService`
    - Build a `RunRequest` from workspace paths and environment, delegate to `IPipelineOrchestrator.StartRunAsync`
    - _Requirements: 6.6_

- [ ] 8. Infrastructure — Update ExecutionEngine for workspace paths
  - [ ] 8.1 Modify `ExecutionEngine` to accept workspace Terraform directory as source directory for CLI commands
    - Use workspace `TerraformDirectoryPath` as the working directory for `terraform init` and `terraform plan`
    - _Requirements: 6.1, 6.3_
  - [ ] 8.2 Pass workspace tfvars file as `-var-file` argument to `terraform plan`
    - _Requirements: 6.2_
  - [ ] 8.3 Add pre-run validation: fail run with descriptive error if Terraform directory or tfvars file no longer exists
    - _Requirements: 6.4, 6.5_

- [ ] 9. Checkpoint — Ensure backend compiles and all infrastructure services are wired
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 10. API layer — FilesystemController
  - [ ] 10.1 Create `FilesystemController` in `src/TerraformValidation.Api/Controllers/`
    - `GET /api/v1/filesystem/browse` with optional query params `path` and `extensionFilter`
    - Inject `IFilesystemBrowser`, return JSON list of entries
    - Return 403 for disallowed paths, 404 for missing paths
    - Follow existing controller patterns (ApiController attribute, route prefix, authorization)
    - _Requirements: 1.1, 1.2, 1.3, 1.4, 1.5, 1.6, 1.8_

- [ ] 11. API layer — WorkspacesController
  - [ ] 11.1 Create `WorkspacesController` in `src/TerraformValidation.Api/Controllers/`
    - `POST /api/v1/workspaces` — create workspace (returns 201)
    - `GET /api/v1/workspaces` — list workspaces with optional `environment` query filter
    - `GET /api/v1/workspaces/{id}` — get workspace by ID
    - `PUT /api/v1/workspaces/{id}` — update workspace
    - `DELETE /api/v1/workspaces/{id}` — delete workspace
    - `POST /api/v1/workspaces/{id}/runs` — trigger run for workspace
    - Return 400 with validation error list on creation/update failures
    - Follow existing `RunsController` patterns for auth policies
    - _Requirements: 3.1, 3.7, 3.8, 3.9, 6.6, 7.1_

- [ ] 12. API layer — DI registration in Program.cs
  - [ ] 12.1 Update `src/TerraformValidation.Api/Program.cs`
    - Bind `WorkspaceConfig` to `Platform:Workspace` config section
    - Register `IWorkspaceRepository` → `WorkspaceRepository` (scoped)
    - Register `IFilesystemBrowser` → `FilesystemBrowser` (scoped)
    - Register `IWorkspaceValidator` → `WorkspaceValidator` (scoped)
    - Register `IWorkspaceService` → `WorkspaceService` (scoped)
    - _Requirements: 1.1, 2.1, 3.1, 5.1_
  - [ ] 12.2 Add default `AllowedRoots` configuration to `appsettings.Development.json`
    - _Requirements: 1.3, 1.4_

- [x] 13. Checkpoint — Ensure full backend compiles and API endpoints are reachable
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 14. Frontend — API client functions for filesystem and workspace CRUD
  - [ ] 14.1 Add workspace and filesystem types and API functions to `packages/frontend/src/api/client.ts`
    - `FilesystemEntry` interface (name, fullPath, type, sizeBytes)
    - `WorkspaceDetail` interface (id, name, terraformDirectoryPath, tfvarsFilePath, environment, createdAt, updatedAt)
    - `CreateWorkspaceRequest`, `UpdateWorkspaceRequest` interfaces
    - `browseFilesystem(path?, extensionFilter?)` → `GET /api/v1/filesystem/browse`
    - `createWorkspace(request)` → `POST /api/v1/workspaces`
    - `listWorkspaces(environment?)` → `GET /api/v1/workspaces`
    - `getWorkspace(id)` → `GET /api/v1/workspaces/{id}`
    - `updateWorkspace(id, request)` → `PUT /api/v1/workspaces/{id}`
    - `deleteWorkspace(id)` → `DELETE /api/v1/workspaces/{id}`
    - `triggerWorkspaceRun(id)` → `POST /api/v1/workspaces/{id}/runs`
    - _Requirements: 1.1, 3.1, 7.1_

- [ ] 15. Frontend — FolderPicker component
  - [ ] 15.1 Create `FolderPicker` component in `packages/frontend/src/components/workspace/`
    - Navigable folder tree that calls `browseFilesystem` API
    - Display each directory entry with its name, allow expanding subdirectories on click
    - Accept `onSelect(path)` callback prop
    - Show loading state while fetching
    - Handle and display API errors (403 for disallowed paths, 404 for missing)
    - _Requirements: 4.2, 4.10_

- [ ] 16. Frontend — FilePicker component
  - [ ] 16.1 Create `FilePicker` component in `packages/frontend/src/components/workspace/`
    - Filtered file list that calls `browseFilesystem` with extension filter
    - Display each matching file with name and file size
    - Accept `extensionFilter` and `directoryPath` props
    - Accept `onSelect(path)` callback prop
    - _Requirements: 4.3, 4.11_

- [ ] 17. Frontend — WorkspaceWizard component
  - [ ] 17.1 Create `WorkspaceWizard` component in `packages/frontend/src/components/workspace/`
    - Multi-step form displayed as modal or full-page with step progression indicators
    - Step 1: "Select Terraform Directory" using FolderPicker
    - Step 2: "Select tfvars File" using FilePicker with `.tfvars.json` extension filter, scoped to selected directory
    - Step 3: "Name Workspace" with text input and optional environment selector dropdown
    - Allow navigating back to previous steps to change selections
    - On "Create Workspace" click: submit to `createWorkspace` API
    - Show loading indicator and disable submit while request is in progress
    - Display validation errors from API next to the relevant step
    - On success: close wizard and navigate to the new workspace's detail page
    - _Requirements: 4.1, 4.2, 4.3, 4.4, 4.5, 4.6, 4.7, 4.8, 4.9_

- [ ] 18. Frontend — Update WorkspaceListPage and useWorkspaces hook
  - [ ] 18.1 Update `useWorkspaces` hook in `packages/frontend/src/hooks/useWorkspaces.ts`
    - Fetch from `listWorkspaces` API instead of deriving from `getEnvironments`
    - Map `WorkspaceDetail` response to existing `Workspace` type, adding `terraformDirectoryPath` and `tfvarsFilePath` fields
    - _Requirements: 7.2_
  - [ ] 18.2 Update `Workspace` type in `packages/frontend/src/types/index.ts`
    - Add optional `terraformDirectoryPath` and `tfvarsFilePath` fields
    - _Requirements: 7.3_
  - [ ] 18.3 Update `WorkspaceListPage` to show local path info and wire "New Workspace" button
    - Display Terraform directory path in workspace entries
    - Wire "New Workspace" button to open WorkspaceWizard
    - Maintain existing search, status filter, and tag filter functionality
    - _Requirements: 7.2, 7.3, 7.4, 7.5, 7.6_

- [ ] 19. Frontend — Update WorkspaceDetailPage
  - [ ] 19.1 Update `WorkspaceDetailPage` to fetch workspace by ID from the workspace API
    - Use `getWorkspace(id)` instead of finding workspace from the environments-derived list
    - Display Terraform directory path and tfvars file path in the overview metadata sidebar
    - Wire "Trigger Run" action to `triggerWorkspaceRun` API
    - _Requirements: 7.4, 6.6_

- [x] 20. Checkpoint — Ensure frontend compiles and all pages render
  - Ensure all tests pass, ask the user if questions arise.

- [ ]* 21. Optional — File watcher BackgroundService
  - [ ]* 21.1 Create `FileWatcherService` as a `BackgroundService` in `src/TerraformValidation.Infrastructure/Services/`
    - Monitor Terraform directories of active workspaces using `FileSystemWatcher`
    - Debounce rapid file change events within a configurable window
    - Publish notification events (workspace ID, changed file path, change type) via `IEventPublisher`
    - Stop watching if directory is deleted or inaccessible, log warning
    - Gate behind `file_watcher` feature flag — do not start if disabled
    - _Requirements: 8.1, 8.2, 8.4, 8.5, 8.6_
  - [ ]* 21.2 Add frontend Toast notification for file change events
    - Subscribe to file change SSE events for the currently viewed workspace
    - Display Toast notification when workspace files change
    - _Requirements: 8.3_

- [ ]* 22. Optional — Unit and integration tests
  - [ ]* 22.1 Write unit tests for `WorkspaceValidator`
    - Test directory existence, `.tf` file presence, tfvars JSON parsing, name uniqueness, name format
    - Test that all errors are collected and returned together
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.5, 5.6, 5.7, 5.8_
  - [ ]* 22.2 Write unit tests for `FilesystemBrowser`
    - Test extension filtering, AllowedRoots enforcement, symlink handling, missing path handling
    - _Requirements: 1.2, 1.4, 1.5, 1.7_
  - [ ]* 22.3 Write unit tests for `WorkspaceService`
    - Test create with validation pass/fail, list with filter, get/update/delete flows
    - _Requirements: 3.1, 3.7, 3.8_
  - [ ]* 22.4 Write integration tests for WorkspacesController endpoints
    - Test full CRUD flow through the API
    - _Requirements: 3.1, 3.8, 3.9, 7.1_

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirement clauses for traceability
- Backend uses C# / .NET 8 following existing patterns in the codebase
- Frontend uses TypeScript / React following existing component and API patterns
- Checkpoints ensure incremental validation at key integration points
