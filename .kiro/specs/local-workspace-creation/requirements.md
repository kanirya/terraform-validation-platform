# Requirements Document

## Introduction

The Local Workspace Creation feature extends the Terraform Validation & Simulation Platform to support workspaces backed by Terraform files on the user's local filesystem. Currently, workspaces are derived from environment configurations and lack the ability to point at arbitrary local directories containing `.tf` files. This feature adds a complete workspace creation flow: a backend API for browsing the local filesystem, a workspace configuration persistence layer, a multi-step creation wizard in the frontend, validation of local Terraform sources, and integration with the existing Execution Engine so that runs use the stored local paths as their source directory. Since the platform is a local development tool (backend and user files on the same machine), the filesystem browse API is scoped to user-specified root directories for security.

## Glossary

- **Workspace_Service**: The backend service responsible for creating, reading, updating, and deleting workspace configurations, implemented as an Application-layer service in the .NET backend.
- **Workspace_Entity**: The domain entity representing a saved workspace configuration, containing a unique name, the local Terraform directory path, the tfvars file path, and the associated environment.
- **Filesystem_Browser**: The backend API endpoint that lists directories and files on the local machine, with support for extension filtering and path restriction to configured root directories.
- **Allowed_Root**: A configured directory path that the Filesystem_Browser is permitted to browse within; requests for paths outside all Allowed_Roots are rejected.
- **Workspace_Wizard**: The frontend multi-step form component that guides the user through selecting a Terraform directory, selecting a tfvars file, and naming the workspace.
- **Folder_Picker**: A UI sub-component within the Workspace_Wizard that displays a navigable folder tree by calling the Filesystem_Browser API, allowing the user to select a directory.
- **File_Picker**: A UI sub-component within the Workspace_Wizard that displays a filtered file list by calling the Filesystem_Browser API, allowing the user to select a file matching a given extension filter.
- **Workspace_Validator**: The backend module that validates workspace inputs on creation: verifying the Terraform directory exists and contains `.tf` files, verifying the tfvars file exists and is valid JSON, and verifying the workspace name is unique.
- **Workspace_Repository**: The data access interface for persisting and querying Workspace_Entity records in the PostgreSQL database via Entity Framework Core.
- **File_Watcher**: An optional backend service that monitors a workspace's local Terraform directory for file changes and publishes notifications when changes are detected.

## Requirements

### Requirement 1: Filesystem Browse API

**User Story:** As a platform user, I want to browse directories and files on my local machine from the UI, so that I can select the Terraform directory and tfvars file for a new workspace.

#### Acceptance Criteria

1. THE Filesystem_Browser SHALL expose a REST endpoint that accepts a directory path and returns a list of entries (subdirectories and files) within that directory.
2. WHEN a request includes an extension filter parameter, THE Filesystem_Browser SHALL return only files whose extensions match the filter, along with all subdirectories.
3. WHEN a request omits the path parameter, THE Filesystem_Browser SHALL return the contents of the default Allowed_Root directory.
4. IF a requested path is outside all configured Allowed_Roots, THEN THE Filesystem_Browser SHALL reject the request with an HTTP 403 status code and a descriptive error message.
5. IF a requested path does not exist on the filesystem, THEN THE Filesystem_Browser SHALL return an HTTP 404 status code with a descriptive error message.
6. THE Filesystem_Browser SHALL return each entry with its name, full path, type (directory or file), and file size in bytes for files.
7. THE Filesystem_Browser SHALL not follow symbolic links that resolve to paths outside the Allowed_Roots.
8. THE Filesystem_Browser SHALL serialize directory listing responses to JSON and parse them back, producing equivalent listing data (round-trip property).

### Requirement 2: Workspace Configuration Storage

**User Story:** As a platform user, I want my workspace configurations to be saved persistently, so that I can return to the platform and see my previously created workspaces.

#### Acceptance Criteria

1. THE Workspace_Repository SHALL persist Workspace_Entity records in the PostgreSQL database using Entity Framework Core.
2. THE Workspace_Entity SHALL store the following fields: unique identifier, workspace name, Terraform directory path, tfvars file path, environment name, creation timestamp, and last-updated timestamp.
3. THE Workspace_Repository SHALL support querying all workspace records with optional filtering by environment name.
4. THE Workspace_Repository SHALL support retrieving a single workspace record by its unique identifier.
5. THE Workspace_Repository SHALL support updating the Terraform directory path, tfvars file path, and environment name of an existing workspace record.
6. THE Workspace_Repository SHALL support deleting a workspace record by its unique identifier.
7. THE Workspace_Entity SHALL enforce that the workspace name is unique across all records at the database level using a unique constraint.

### Requirement 3: Workspace Creation API

**User Story:** As a platform user, I want a backend endpoint to create a workspace from local paths, so that the frontend wizard can submit the workspace configuration and have it validated and saved.

#### Acceptance Criteria

1. THE Workspace_Service SHALL expose a REST endpoint that accepts a workspace name, Terraform directory path, tfvars file path, and environment name, and creates a new Workspace_Entity.
2. WHEN a workspace creation request is received, THE Workspace_Validator SHALL verify that the specified Terraform directory exists on the local filesystem.
3. WHEN a workspace creation request is received, THE Workspace_Validator SHALL verify that the specified Terraform directory contains at least one file with a `.tf` extension.
4. WHEN a workspace creation request is received, THE Workspace_Validator SHALL verify that the specified tfvars file exists on the local filesystem and has a `.tfvars.json` extension.
5. WHEN a workspace creation request is received, THE Workspace_Validator SHALL verify that the specified tfvars file contains valid JSON by parsing its contents.
6. WHEN a workspace creation request is received, THE Workspace_Validator SHALL verify that the specified workspace name is not already in use by an existing Workspace_Entity.
7. IF any validation check fails, THEN THE Workspace_Service SHALL reject the request with an HTTP 400 status code and a response body listing all validation errors.
8. WHEN a workspace is created successfully, THE Workspace_Service SHALL return an HTTP 201 status code with the created Workspace_Entity data including its generated unique identifier.
9. THE Workspace_Service SHALL serialize workspace creation responses to JSON and parse them back, producing equivalent workspace data (round-trip property).

### Requirement 4: Workspace Creation UI — Multi-Step Wizard

**User Story:** As a platform user, I want a guided multi-step form to create a workspace, so that I can select my Terraform directory, tfvars file, and name the workspace in a clear, step-by-step flow.

#### Acceptance Criteria

1. WHEN a user clicks the "New Workspace" button on the Workspace_List_Page, THE Workspace_Wizard SHALL open as a modal or full-page form displaying all steps on a single page with clear step progression indicators.
2. THE Workspace_Wizard SHALL display Step 1 as "Select Terraform Directory" containing a Folder_Picker that calls the Filesystem_Browser API to display a navigable folder tree.
3. THE Workspace_Wizard SHALL display Step 2 as "Select tfvars File" containing a File_Picker that calls the Filesystem_Browser API with an extension filter of `.tfvars.json` to display matching files.
4. THE Workspace_Wizard SHALL display Step 3 as "Name Workspace" containing a text input for the workspace name and an optional environment selector dropdown.
5. WHEN the user completes all three steps and clicks "Create Workspace", THE Workspace_Wizard SHALL submit the collected data to the Workspace Creation API endpoint.
6. WHILE the creation request is in progress, THE Workspace_Wizard SHALL display a loading indicator and disable the submit button.
7. WHEN the creation API returns validation errors, THE Workspace_Wizard SHALL display each error message next to the relevant step.
8. WHEN the creation API returns success, THE Workspace_Wizard SHALL close the wizard and navigate to the newly created workspace's detail page.
9. THE Workspace_Wizard SHALL allow the user to navigate back to previous steps to change selections before submitting.
10. THE Folder_Picker SHALL display each directory entry with its name and allow the user to expand subdirectories by clicking.
11. THE File_Picker SHALL display each matching file with its name and file size.

### Requirement 5: Workspace Validation

**User Story:** As a platform user, I want the platform to validate my workspace configuration on creation, so that I am alerted to problems before attempting a Terraform run.

#### Acceptance Criteria

1. WHEN a workspace creation request specifies a Terraform directory path, THE Workspace_Validator SHALL verify that the path exists and is a directory on the local filesystem.
2. WHEN a workspace creation request specifies a Terraform directory path, THE Workspace_Validator SHALL verify that the directory contains at least one file with a `.tf` extension.
3. WHEN a workspace creation request specifies a tfvars file path, THE Workspace_Validator SHALL verify that the file exists on the local filesystem.
4. WHEN a workspace creation request specifies a tfvars file path, THE Workspace_Validator SHALL verify that the file content is valid JSON by attempting to parse it.
5. IF the tfvars file contains invalid JSON, THEN THE Workspace_Validator SHALL return an error message that includes the JSON parse error description.
6. WHEN a workspace creation request specifies a workspace name, THE Workspace_Validator SHALL verify that no existing Workspace_Entity has the same name.
7. WHEN a workspace creation request specifies a workspace name, THE Workspace_Validator SHALL verify that the name contains only alphanumeric characters, hyphens, and underscores, and is between 1 and 128 characters in length.
8. THE Workspace_Validator SHALL collect all validation errors and return them together in a single response, rather than stopping at the first error.

### Requirement 6: Run Execution with Local Files

**User Story:** As a platform user, I want to trigger Terraform runs against my local workspace files, so that I can validate and plan infrastructure changes using the files on my machine.

#### Acceptance Criteria

1. WHEN a run is triggered for a Workspace_Entity, THE Execution_Engine SHALL use the workspace's stored Terraform directory path as the source directory for Terraform CLI commands.
2. WHEN a run is triggered for a Workspace_Entity, THE Execution_Engine SHALL use the workspace's stored tfvars file path as the variable file argument for `terraform plan` via the `-var-file` flag.
3. WHEN a run is triggered for a Workspace_Entity, THE Execution_Engine SHALL use the workspace's stored environment name to resolve the environment configuration (backend path, state isolation, provider config).
4. IF the workspace's Terraform directory no longer exists at run time, THEN THE Execution_Engine SHALL fail the run with a descriptive error indicating the directory was not found.
5. IF the workspace's tfvars file no longer exists at run time, THEN THE Execution_Engine SHALL fail the run with a descriptive error indicating the tfvars file was not found.
6. THE Workspace_Service SHALL expose a REST endpoint to trigger a run for a specific workspace by its unique identifier.

### Requirement 7: Workspace List Integration

**User Story:** As a platform user, I want to see my created workspaces in the workspace list with their local path information, so that I can manage and access all my workspaces from one place.

#### Acceptance Criteria

1. THE Workspace_Service SHALL expose a REST endpoint that returns all Workspace_Entity records, supporting optional filtering by environment name.
2. WHEN the Workspace_List_Page loads, THE UI SHALL fetch workspace data from the Workspace_Service list endpoint instead of deriving workspaces solely from environment configurations.
3. Each workspace entry in the Workspace_List_Page SHALL display the workspace name, environment, Terraform directory path, and last run status.
4. WHEN a user clicks a workspace entry, THE Workspace_List_Page SHALL navigate to the Workspace_Detail_Page for that workspace, passing the workspace's unique identifier.
5. THE Workspace_List_Page SHALL continue to support search, status filtering, and tag filtering for the workspace list.
6. THE Workspace_List_Page SHALL display the "New Workspace" button that opens the Workspace_Wizard.

### Requirement 8: File Watcher (Optional)

**User Story:** As a platform user, I want to be notified when files in my workspace's Terraform directory change, so that I can re-run validation without manually checking for changes.

#### Acceptance Criteria

1. WHERE the file_watcher Feature_Flag is enabled, THE File_Watcher SHALL monitor the Terraform directory of each active Workspace_Entity for file creation, modification, and deletion events.
2. WHEN a file change is detected in a watched directory, THE File_Watcher SHALL publish a notification event containing the workspace identifier, the changed file path, and the change type (created, modified, deleted).
3. WHEN the UI receives a file change notification for the currently viewed workspace, THE UI SHALL display a Toast_Notification informing the user that workspace files have changed.
4. THE File_Watcher SHALL debounce rapid successive file change events, emitting a single notification per workspace within a configurable debounce window.
5. WHERE the file_watcher Feature_Flag is disabled, THE Platform SHALL not start the File_Watcher service.
6. IF a watched directory is deleted or becomes inaccessible, THEN THE File_Watcher SHALL stop watching that directory and log a warning.
