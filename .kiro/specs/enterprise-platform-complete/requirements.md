# Requirements Document

## Introduction

This feature represents a major expansion of the Terraform Validation Platform into a full enterprise-grade infrastructure management suite. It adds seven capabilities: (1) Desktop Application — a native Tauri-based desktop client for Windows, Mac, and Linux wrapping the existing React frontend with offline support, system tray notifications, auto-updates, and native file system access; (2) Dev/Test Environment Workflow — admin-designated workspace environments with sandboxed development workspaces, promotion pipelines with approval gates, per-environment variable overrides, and automatic cleanup; (3) Multi-Model AI Chat — model selector supporting Claude, GPT, DeepSeek, and Gemini with per-workspace and per-user preferences, org-level and personal API key management, and markdown rendering; (4) Private Module Registry — an organization-scoped Terraform module registry for uploading, versioning, and discovering reusable modules; (5) Enhanced Cost Estimation — real AWS pricing API integration with per-resource cost breakdowns, monthly estimates, and cost change deltas; (6) SSO/SAML Authentication — enterprise single sign-on via SAML 2.0 and OIDC with user auto-provisioning and group-to-team mapping; (7) Audit Log Export — configurable export of audit logs to S3, CloudWatch, or SIEM systems with retention policies and a filterable audit trail UI.

## Glossary

- **Desktop_Application**: The native Tauri-based desktop client that wraps the React frontend and connects to the .NET API backend.
- **Tauri_Shell**: The Tauri runtime environment providing native OS capabilities to the Desktop_Application.
- **Offline_Queue**: The local persistence layer in the Desktop_Application that stores API requests made while offline for later synchronization.
- **Auto_Updater**: The Desktop_Application component that checks for, downloads, and installs application updates.
- **System_Tray**: The OS-level notification area integration providing persistent application presence and quick-access menu.
- **Workspace_Environment**: A classification label (development, staging, production) assigned to a workspace that determines its behavior, constraints, and promotion eligibility.
- **Promotion_Pipeline**: The workflow that moves infrastructure changes from a development workspace through staging to production with approval gates at each transition.
- **Approval_Gate**: A checkpoint in the Promotion_Pipeline requiring explicit approval from designated reviewers before changes proceed to the next environment.
- **Environment_Variable_Override**: A variable value specific to a particular Workspace_Environment that overrides the base workspace variable during runs in that environment.
- **Sandbox**: An isolation boundary applied to development Workspace_Environments that restricts resource creation scope and enforces shorter lock timeouts.
- **Model_Provider**: An AI model backend (Anthropic Claude, OpenAI GPT, DeepSeek, Google Gemini) available for selection in the AI chat interface.
- **Model_Selector**: The UI dropdown component in the agent panel that allows users to choose which Model_Provider to use for AI interactions.
- **AI_Chat_Service**: The backend service that routes AI chat requests to the selected Model_Provider using configured API keys.
- **Module_Registry**: The organization-scoped repository for storing, versioning, and discovering reusable Terraform modules.
- **Module_Version**: A specific published release of a Terraform module in the Module_Registry, identified by semantic version.
- **Module_Registry_Service**: The backend service responsible for module upload, version management, and discovery.
- **Cost_Estimator**: The enhanced backend service that queries real AWS pricing data to produce per-resource cost breakdowns.
- **Cost_Breakdown**: A structured report showing estimated monthly costs per resource, totals, and change deltas between plans.
- **Pricing_API_Client**: The component that interfaces with the AWS Pricing API to retrieve current resource pricing data.
- **SSO_Provider**: An external identity provider configured for SAML 2.0 or OIDC authentication.
- **SSO_Service**: The backend service that handles SAML/OIDC authentication flows, user provisioning, and group mapping.
- **SAML_Assertion**: The XML-based authentication response from a SAML 2.0 identity provider containing user identity and attributes.
- **OIDC_Token**: The JWT-based identity token from an OpenID Connect provider containing user claims.
- **Auto_Provisioning**: The automatic creation of a user account in the platform upon first successful SSO authentication.
- **Group_Mapping**: The configuration that maps identity provider groups to platform teams for automatic role assignment.
- **Audit_Log_Exporter**: The backend service that exports audit log entries to external storage or SIEM destinations.
- **Export_Destination**: A configured target (S3 bucket, CloudWatch log group, or SIEM endpoint) for audit log export.
- **Retention_Policy**: The configuration that defines how long audit logs are retained before automatic deletion.
- **Audit_Trail_UI**: The frontend interface for browsing, filtering, and searching audit log entries.

## Requirements

### Requirement 1: Desktop Application Shell and Connectivity

**User Story:** As a platform user, I want a native desktop application that provides the same functionality as the web interface, so that I can manage infrastructure without keeping a browser tab open.

#### Acceptance Criteria

1. THE Desktop_Application SHALL package the existing React frontend within a Tauri webview shell targeting Windows 10+, macOS 12+, and Ubuntu 22.04+.
2. WHEN the Desktop_Application starts, THE Tauri_Shell SHALL establish a connection to the configured .NET API backend URL.
3. WHEN the user authenticates in the Desktop_Application, THE Tauri_Shell SHALL store the JWT token securely in the OS-native credential store (Windows Credential Manager, macOS Keychain, or Linux Secret Service).
4. THE Desktop_Application SHALL allow the user to configure the API backend URL through a settings panel.
5. WHEN the Desktop_Application detects a network connectivity loss, THE Tauri_Shell SHALL display a connectivity status indicator in the application header.
6. THE Desktop_Application SHALL support all existing platform features available in the web frontend without degradation.

### Requirement 2: Desktop System Tray and Notifications

**User Story:** As a platform user, I want system tray notifications for important events, so that I stay informed about run completions, drift alerts, and approval requests without switching to the application.

#### Acceptance Criteria

1. WHEN the Desktop_Application is running, THE System_Tray SHALL display a persistent application icon in the OS notification area.
2. WHEN a run completes (success or failure), THE System_Tray SHALL display a native OS notification with the workspace name, run status, and a click-to-open action.
3. WHEN drift is detected on a workspace the user has access to, THE System_Tray SHALL display a native OS notification with the workspace name and drift summary.
4. WHEN a promotion approval is requested for a workspace the user is a reviewer of, THE System_Tray SHALL display a native OS notification with the workspace name and promotion details.
5. THE Desktop_Application SHALL provide a notification preferences panel where users can enable or disable notifications per event category (runs, drift, approvals, errors).
6. WHEN the user clicks a notification, THE Desktop_Application SHALL open and navigate to the relevant page (run detail, drift report, or approval request).

### Requirement 3: Desktop Auto-Update

**User Story:** As a platform user, I want the desktop application to update itself automatically, so that I always have the latest features and security patches without manual downloads.

#### Acceptance Criteria

1. WHEN the Desktop_Application starts, THE Auto_Updater SHALL check for available updates from the configured update server.
2. WHEN a new version is available, THE Auto_Updater SHALL display a non-blocking notification informing the user of the update with version number and changelog summary.
3. WHEN the user accepts an update, THE Auto_Updater SHALL download the update in the background and display download progress.
4. WHEN the update download completes, THE Auto_Updater SHALL prompt the user to restart the application to apply the update.
5. IF the update download fails, THEN THE Auto_Updater SHALL retry up to 3 times with exponential backoff and display an error message if all retries fail.
6. THE Auto_Updater SHALL verify the cryptographic signature of downloaded updates before applying them.

### Requirement 4: Desktop Offline Queue

**User Story:** As a platform user, I want to queue actions while offline and have them execute when connectivity returns, so that temporary network issues do not block my workflow.

#### Acceptance Criteria

1. WHILE the Desktop_Application is offline, THE Offline_Queue SHALL store user-initiated write operations (run triggers, variable updates, workspace settings changes) in a local SQLite database.
2. WHEN network connectivity is restored, THE Offline_Queue SHALL replay queued operations in FIFO order against the API backend.
3. WHEN a queued operation succeeds during replay, THE Offline_Queue SHALL remove the operation from the local store and display a success notification.
4. IF a queued operation fails during replay (conflict or validation error), THEN THE Offline_Queue SHALL mark the operation as failed, display an error notification with details, and continue processing remaining queued operations.
5. THE Offline_Queue SHALL display a badge on the application header showing the count of pending queued operations.
6. THE Desktop_Application SHALL allow the user to view, reorder, and cancel individual queued operations before they are replayed.

### Requirement 5: Desktop Native File System Access

**User Story:** As a platform user, I want the desktop application to access local .tf project files, so that I can browse and validate Terraform configurations directly from my file system.

#### Acceptance Criteria

1. THE Desktop_Application SHALL provide a "Open Local Project" action that opens a native OS directory picker.
2. WHEN the user selects a directory, THE Tauri_Shell SHALL scan the directory for .tf files and display the project structure in a file tree panel.
3. WHEN the user selects a .tf file from the file tree, THE Desktop_Application SHALL display the file contents in a read-only syntax-highlighted viewer.
4. THE Desktop_Application SHALL provide a "Validate Locally" action that runs terraform validate on the selected project directory using a locally installed Terraform CLI.
5. IF the local Terraform CLI is not found, THEN THE Desktop_Application SHALL display an error message with instructions for installing Terraform.
6. THE Desktop_Application SHALL provide an "Upload to Workspace" action that pushes the local .tf project files to a selected workspace on the platform.

### Requirement 6: Workspace Environment Designation

**User Story:** As an organization admin, I want to designate workspaces with environment labels (development, staging, production), so that I can enforce different behaviors and constraints per environment tier.

#### Acceptance Criteria

1. THE Workspace_Environment SHALL support exactly three environment tiers: "development", "staging", and "production".
2. WHEN an admin creates or edits a workspace, THE workspace settings SHALL provide an environment tier selector.
3. THE workspace list and detail pages SHALL display the Workspace_Environment as a color-coded badge (blue for development, yellow for staging, red for production).
4. WHEN a workspace has no environment assigned, THE platform SHALL treat the workspace as "development" by default.
5. THE API SHALL expose the environment tier as a filterable field on workspace list endpoints.
6. WHEN an admin changes a workspace environment tier from production to a lower tier, THE platform SHALL require confirmation with a warning about reduced protections.

### Requirement 7: Development Workspace Sandbox

**User Story:** As a platform operator, I want development workspaces to operate in a sandboxed mode with shorter lock timeouts and auto-cleanup, so that they do not consume excessive resources or block other users.

#### Acceptance Criteria

1. WHILE a workspace has environment tier "development", THE platform SHALL enforce a maximum lock timeout of 10 minutes (compared to 60 minutes for staging and production).
2. WHILE a workspace has environment tier "development", THE platform SHALL automatically release workspace locks that exceed the lock timeout without requiring manual intervention.
3. WHILE a workspace has environment tier "development", THE platform SHALL enforce an auto-cleanup policy that archives workspaces with no runs for 30 consecutive days.
4. WHEN a development workspace is scheduled for auto-cleanup, THE platform SHALL send a notification to workspace members 7 days before archival.
5. THE platform SHALL allow admins to configure the auto-cleanup period (7, 14, 30, 60, 90 days) at the organization level for development workspaces.
6. WHILE a workspace has environment tier "development", THE platform SHALL skip approval gates for plan-to-apply transitions (auto-approve enabled by default).

### Requirement 8: Promotion Pipeline Workflow

**User Story:** As a platform user, I want to promote infrastructure changes from development through staging to production with mandatory approval gates, so that changes are validated at each tier before reaching production.

#### Acceptance Criteria

1. WHEN a run is successfully applied in a development workspace, THE platform SHALL enable a "Promote to Staging" action on the run detail page.
2. WHEN a user initiates a promotion, THE Promotion_Pipeline SHALL create a new run in the target environment workspace using the same Terraform configuration version.
3. WHEN a promotion targets a staging or production workspace, THE Approval_Gate SHALL require approval from at least one designated reviewer before the run proceeds to apply.
4. THE Approval_Gate SHALL allow organization admins to configure the minimum number of required approvers per environment tier (default: 1 for staging, 2 for production).
5. WHEN all required approvals are collected, THE Promotion_Pipeline SHALL automatically transition the run to apply phase.
6. IF any reviewer rejects a promotion, THEN THE Promotion_Pipeline SHALL mark the promotion as "rejected" and notify the requesting user with the rejection reason.
7. THE Promotion_Pipeline SHALL record the full promotion chain (development run → staging run → production run) for traceability.
8. WHEN a promotion is pending approval, THE platform SHALL display the pending promotion with reviewer status on the run detail page.

### Requirement 9: Per-Environment Variable Overrides

**User Story:** As a platform user, I want to define variable overrides specific to each environment tier, so that the same Terraform configuration uses appropriate values (account IDs, instance sizes, replica counts) per environment.

#### Acceptance Criteria

1. THE platform SHALL allow users to define Environment_Variable_Overrides on workspace variables, specifying different values for development, staging, and production tiers.
2. WHEN a run executes in a workspace with a specific Workspace_Environment, THE Variable_Merger SHALL apply the Environment_Variable_Override for that tier, falling back to the base variable value if no override exists.
3. THE workspace variables UI SHALL display a multi-column view showing the base value and override values for each configured environment tier.
4. WHEN an admin creates an Environment_Variable_Override, THE platform SHALL validate that the target environment tier matches the workspace environment tier or is used by linked promotion workspaces.
5. THE API SHALL expose environment override CRUD endpoints nested under the workspace variables endpoints.
6. IF a variable has a sensitive flag, THEN all Environment_Variable_Overrides for that variable SHALL also be masked in API responses.

### Requirement 10: Multi-Model AI Chat Model Selection

**User Story:** As a platform user, I want to choose which AI model powers the chat assistant, so that I can use the model that best fits my preference or task requirements.

#### Acceptance Criteria

1. THE Model_Selector SHALL display a dropdown in the AI agent panel listing all configured Model_Providers: Anthropic Claude, OpenAI GPT, DeepSeek, and Google Gemini.
2. WHEN the user selects a Model_Provider from the dropdown, THE AI_Chat_Service SHALL route subsequent chat messages to the selected provider.
3. THE Model_Selector SHALL display only Model_Providers that have valid API keys configured (either org-level or user-level).
4. THE Model_Selector SHALL persist the user's selection as a per-workspace preference, defaulting to the user-level preference if no workspace preference is set.
5. WHEN no user preference exists, THE Model_Selector SHALL default to the organization-level default model configured by an admin.
6. THE Model_Selector SHALL display each Model_Provider with its name, icon, and a brief description of capabilities.

### Requirement 11: AI Chat API Key Management

**User Story:** As an organization admin, I want to manage API keys for AI model providers centrally, and allow users to optionally use their own personal keys, so that the organization controls costs while giving power users flexibility.

#### Acceptance Criteria

1. THE organization settings SHALL provide an "AI Configuration" section where admins can enter API keys for each Model_Provider.
2. THE AI_Chat_Service SHALL store API keys encrypted at rest using the platform's secret management infrastructure.
3. WHEN an admin sets an org-level API key for a Model_Provider, THE AI_Chat_Service SHALL make that provider available to all organization members.
4. THE user profile settings SHALL provide a "Personal AI Keys" section where users can enter their own API keys for any Model_Provider.
5. WHEN a user has a personal API key configured for the selected Model_Provider, THE AI_Chat_Service SHALL use the personal key instead of the org-level key.
6. THE AI_Chat_Service SHALL validate API keys by making a minimal test request to the provider upon save, displaying success or error feedback.
7. IF both org-level and user-level API keys are absent for a Model_Provider, THEN THE Model_Selector SHALL disable that provider option with a tooltip explaining that no key is configured.

### Requirement 12: AI Chat Markdown Rendering and Multi-Model Routing

**User Story:** As a platform user, I want AI responses rendered with proper markdown formatting and code highlighting, so that Terraform code snippets and explanations are readable and actionable.

#### Acceptance Criteria

1. WHEN the AI_Chat_Service receives a response from a Model_Provider, THE agent panel SHALL render the response using full markdown support including headings, lists, bold, italic, links, and tables.
2. WHEN the AI response contains fenced code blocks, THE agent panel SHALL render the code with syntax highlighting appropriate to the specified language (HCL, JSON, YAML, bash).
3. WHEN the AI response contains inline code, THE agent panel SHALL render the code with a monospace font and distinct background.
4. THE AI_Chat_Service SHALL maintain conversation context per workspace session, sending previous messages as context to the Model_Provider.
5. WHEN the user switches Model_Provider mid-conversation, THE AI_Chat_Service SHALL carry forward the conversation history to the new provider.
6. IF the selected Model_Provider returns an error (rate limit, invalid key, service unavailable), THEN THE AI_Chat_Service SHALL display a descriptive error message and suggest switching to an alternative provider.
7. THE AI_Chat_Service SHALL enforce a maximum token limit per request configurable at the organization level (default 4096 output tokens).

### Requirement 13: Private Module Registry Upload and Versioning

**User Story:** As a platform user, I want to upload Terraform modules to a private registry scoped to my organization, so that teams can share and reuse infrastructure components.

#### Acceptance Criteria

1. THE Module_Registry_Service SHALL store modules scoped to an organization with the following fields: id, organizationId, name, namespace, provider, description, sourceUrl, createdAt, and updatedAt.
2. WHEN a user uploads a module, THE Module_Registry_Service SHALL validate the module archive contains a valid root module (at minimum a main.tf or equivalent .tf file).
3. WHEN a user publishes a Module_Version, THE Module_Registry_Service SHALL validate the version string conforms to semantic versioning (MAJOR.MINOR.PATCH).
4. THE Module_Registry_Service SHALL store the module archive (tar.gz) in the configured artifact storage (S3) with organization-scoped path isolation.
5. IF a module version already exists for the same module with the same version string, THEN THE Module_Registry_Service SHALL return a conflict error.
6. WHEN a module version is published, THE Module_Registry_Service SHALL extract and store module metadata: input variables, output values, required providers, and resource types.
7. THE Module_Registry_Service SHALL enforce a maximum module archive size of 50 MB per version.

### Requirement 14: Private Module Registry Discovery and Usage

**User Story:** As a platform user, I want to browse and search available modules in my organization's registry, so that I can find and reference reusable components in my workspace configurations.

#### Acceptance Criteria

1. THE Module_Registry SHALL provide a searchable catalog page listing all modules in the organization with name, latest version, description, and download count.
2. THE Module_Registry SHALL support text search by module name, namespace, provider, and description.
3. WHEN a user views a module detail page, THE Module_Registry SHALL display all published versions, input variables, outputs, required providers, resource types, and a README if present.
4. THE Module_Registry SHALL display a copy-to-clipboard source reference snippet formatted for use in Terraform configurations (e.g., `source = "app.example.com/{org}/{module}/{provider}"`).
5. WHEN a workspace configuration references a module from the private registry, THE platform SHALL resolve the module source during plan execution by downloading the specified version from the Module_Registry.
6. THE Module_Registry SHALL provide a "Versions" tab showing all published versions with release dates and changelogs.
7. THE Module_Registry_Service SHALL track download counts per module version for usage analytics.

### Requirement 15: Private Module Registry API

**User Story:** As a platform integrator, I want REST API endpoints for managing private modules, so that module publishing can be automated via CI/CD pipelines.

#### Acceptance Criteria

1. THE API SHALL provide a `GET /api/v1/registry/modules` endpoint that returns all modules in the organization with pagination and search filtering.
2. THE API SHALL provide a `POST /api/v1/registry/modules` endpoint that creates a new module entry with name, namespace, provider, and description.
3. THE API SHALL provide a `POST /api/v1/registry/modules/{id}/versions` endpoint that accepts a tar.gz archive upload and publishes a new Module_Version.
4. THE API SHALL provide a `GET /api/v1/registry/modules/{id}/versions/{version}/download` endpoint that returns the module archive for the specified version.
5. THE API SHALL provide a `GET /api/v1/registry/modules/{id}` endpoint that returns module metadata including all versions, variables, outputs, and providers.
6. THE API SHALL provide a `DELETE /api/v1/registry/modules/{id}/versions/{version}` endpoint that removes a specific module version (admin only).
7. IF an unauthenticated request is made to any module registry endpoint, THEN THE API SHALL return a 401 status code.
8. IF a non-admin user attempts to delete a module version, THEN THE API SHALL return a 403 status code.

### Requirement 16: Enhanced Cost Estimation with AWS Pricing

**User Story:** As a platform user, I want accurate cost estimates based on real AWS pricing data when I run a plan, so that I can understand the financial impact of infrastructure changes before applying them.

#### Acceptance Criteria

1. WHEN a plan completes, THE Cost_Estimator SHALL query the AWS Pricing API for current pricing data for each resource type in the plan output.
2. THE Cost_Estimator SHALL produce a Cost_Breakdown containing: per-resource monthly cost estimate, total monthly cost for the plan, and cost change delta (new total minus previous total).
3. THE Cost_Breakdown SHALL display costs grouped by resource type (e.g., all EC2 instances together, all RDS instances together).
4. WHEN a plan includes resource changes, THE Cost_Breakdown SHALL show the cost delta per changed resource (cost before vs. cost after the change).
5. THE Cost_Estimator SHALL cache pricing data in Redis with a 24-hour TTL to reduce API calls and improve response time.
6. IF the AWS Pricing API is unavailable, THEN THE Cost_Estimator SHALL use cached pricing data if available, or mark the cost estimate as "unavailable" without blocking the run.
7. THE Cost_Breakdown SHALL display all monetary values in USD with two decimal precision.

### Requirement 17: Cost Estimation UI and Reporting

**User Story:** As a platform user, I want to see cost estimates displayed clearly in the run detail view with breakdowns and comparisons, so that I can make informed decisions about applying changes.

#### Acceptance Criteria

1. THE run detail page SHALL display a "Cost Estimation" panel showing the total estimated monthly cost for the planned infrastructure.
2. THE Cost Estimation panel SHALL display a cost delta indicator showing the change in monthly cost compared to the current state (e.g., "+$47.50/month" or "-$12.00/month").
3. THE Cost Estimation panel SHALL provide an expandable per-resource breakdown listing each resource with its individual monthly cost estimate.
4. WHEN a resource is being created, THE Cost Estimation panel SHALL display the resource cost with a green "+" indicator.
5. WHEN a resource is being destroyed, THE Cost Estimation panel SHALL display the resource cost with a red "-" indicator.
6. WHEN a resource is being modified with a cost change, THE Cost Estimation panel SHALL display both the before and after costs with the delta.
7. THE workspace overview page SHALL display the current total estimated monthly cost for all resources in the workspace.
8. IF cost estimation is marked "unavailable", THEN THE Cost Estimation panel SHALL display a message indicating pricing data is temporarily unavailable.

### Requirement 18: SSO/SAML 2.0 Authentication

**User Story:** As an organization admin, I want to configure SAML 2.0 single sign-on for my organization, so that users authenticate through our corporate identity provider and I can enforce centralized access policies.

#### Acceptance Criteria

1. THE organization settings SHALL provide an "SSO Configuration" section where admins can configure a SAML 2.0 SSO_Provider with entity ID, SSO URL, certificate, and attribute mappings.
2. WHEN a SAML SSO_Provider is configured and enabled, THE login page SHALL display a "Sign in with SSO" button that initiates the SAML authentication flow.
3. WHEN the platform receives a valid SAML_Assertion from the identity provider, THE SSO_Service SHALL authenticate the user and issue a JWT token.
4. THE SSO_Service SHALL validate the SAML_Assertion signature against the configured identity provider certificate.
5. THE SSO_Service SHALL validate the SAML_Assertion audience restriction matches the platform's entity ID.
6. THE SSO_Service SHALL validate the SAML_Assertion timestamp conditions (NotBefore and NotOnOrAfter) with a clock skew tolerance of 5 minutes.
7. IF the SAML_Assertion signature is invalid, THEN THE SSO_Service SHALL reject the authentication and log the failure with details.
8. THE organization settings SHALL allow admins to configure attribute mappings for email, first name, last name, and group membership from SAML assertion attributes.

### Requirement 19: OIDC Authentication

**User Story:** As an organization admin, I want to configure OpenID Connect authentication as an alternative to SAML, so that users can authenticate via identity providers that support OIDC (Azure AD, Okta, Google Workspace).

#### Acceptance Criteria

1. THE organization settings SHALL provide an OIDC configuration section where admins can enter client ID, client secret, issuer URL, and scope.
2. WHEN an OIDC SSO_Provider is configured and enabled, THE login page SHALL display a "Sign in with SSO" button that initiates the OIDC authorization code flow.
3. WHEN the platform receives a valid OIDC_Token from the provider, THE SSO_Service SHALL authenticate the user and issue a JWT token.
4. THE SSO_Service SHALL validate the OIDC_Token signature using the provider's JWKS endpoint.
5. THE SSO_Service SHALL validate the OIDC_Token issuer, audience, and expiration claims.
6. IF the OIDC_Token validation fails, THEN THE SSO_Service SHALL reject the authentication and display an error message to the user.
7. THE SSO_Service SHALL support the standard OIDC scopes: openid, profile, email, and groups.

### Requirement 20: SSO User Auto-Provisioning

**User Story:** As an organization admin, I want users to be automatically created in the platform on their first SSO login, so that I do not need to manually create accounts for each employee.

#### Acceptance Criteria

1. WHEN a user authenticates via SSO for the first time and no matching platform account exists, THE Auto_Provisioning SHALL create a new user account using attributes from the SAML_Assertion or OIDC_Token (email, first name, last name).
2. WHEN auto-provisioning creates a user, THE SSO_Service SHALL assign the user to the organization associated with the SSO_Provider configuration.
3. THE organization settings SHALL allow admins to enable or disable Auto_Provisioning (enabled by default when SSO is configured).
4. IF Auto_Provisioning is disabled, THEN THE SSO_Service SHALL reject authentication for users without an existing platform account and display a message directing them to contact their administrator.
5. WHEN a user is auto-provisioned, THE SSO_Service SHALL assign a default role of "member" within the organization.
6. THE SSO_Service SHALL use the email address from the SSO assertion as the unique identifier for matching existing accounts.

### Requirement 21: SSO Group-to-Team Mapping

**User Story:** As an organization admin, I want identity provider groups to automatically map to platform teams, so that team membership and permissions stay synchronized with our corporate directory.

#### Acceptance Criteria

1. THE organization settings SHALL provide a "Group Mappings" section where admins can map identity provider group names to platform teams.
2. WHEN a user authenticates via SSO and the assertion contains group membership claims, THE Group_Mapping SHALL add the user to the corresponding platform teams.
3. WHEN a user authenticates via SSO and the assertion no longer contains a previously mapped group, THE Group_Mapping SHALL remove the user from the corresponding platform team.
4. THE Group_Mapping SHALL support mapping one identity provider group to one platform team (one-to-one mapping).
5. THE Group_Mapping SHALL support mapping multiple identity provider groups to the same platform team (many-to-one mapping).
6. WHEN a group mapping is created or updated, THE SSO_Service SHALL re-evaluate group membership for all affected users on their next login.
7. THE Group_Mapping SHALL log all team membership changes resulting from SSO group synchronization for audit purposes.

### Requirement 22: Audit Log Export Configuration

**User Story:** As an organization admin, I want to configure audit log export to external storage or SIEM systems, so that audit data is preserved long-term and integrated with our security monitoring infrastructure.

#### Acceptance Criteria

1. THE organization settings SHALL provide an "Audit Export" section where admins can configure one or more Export_Destinations.
2. THE Audit_Log_Exporter SHALL support three destination types: AWS S3 bucket, AWS CloudWatch Logs group, and generic SIEM webhook endpoint (HTTPS POST).
3. WHEN configuring an S3 Export_Destination, THE admin SHALL provide bucket name, prefix, region, and IAM role ARN for cross-account access.
4. WHEN configuring a CloudWatch Export_Destination, THE admin SHALL provide log group name, region, and IAM role ARN.
5. WHEN configuring a SIEM Export_Destination, THE admin SHALL provide the webhook URL, authentication header, and payload format (JSON or CEF).
6. THE Audit_Log_Exporter SHALL validate Export_Destination connectivity by sending a test event upon configuration save.
7. IF Export_Destination connectivity validation fails, THEN THE Audit_Log_Exporter SHALL display an error with details and not save the configuration until connectivity is confirmed.

### Requirement 23: Audit Log Export Execution

**User Story:** As a platform operator, I want audit logs to be exported automatically and reliably to configured destinations, so that compliance and security monitoring operates without manual intervention.

#### Acceptance Criteria

1. WHEN an auditable event occurs (user login, run created, run applied, variable changed, policy updated, workspace created/deleted, team membership changed), THE Audit_Log_Exporter SHALL queue the event for export to all configured Export_Destinations.
2. THE Audit_Log_Exporter SHALL batch export events in groups of up to 100 events or every 60 seconds (whichever comes first) to optimize delivery performance.
3. WHEN exporting to S3, THE Audit_Log_Exporter SHALL write events as newline-delimited JSON files with paths following the pattern: `{prefix}/{year}/{month}/{day}/{hour}/{batch-id}.json`.
4. WHEN exporting to CloudWatch, THE Audit_Log_Exporter SHALL write events as log entries with structured JSON payloads.
5. WHEN exporting to a SIEM webhook, THE Audit_Log_Exporter SHALL POST events as JSON arrays with appropriate content-type headers.
6. IF an export delivery fails, THEN THE Audit_Log_Exporter SHALL retry up to 5 times with exponential backoff (1s, 2s, 4s, 8s, 16s) before marking the batch as failed.
7. IF an export batch fails all retries, THEN THE Audit_Log_Exporter SHALL store the failed batch in a dead-letter queue and send a notification to organization admins.
8. THE Audit_Log_Exporter SHALL include a unique event ID, timestamp, actor (user ID and email), action type, resource type, resource ID, organization ID, and IP address in each exported event.

### Requirement 24: Audit Log Retention Policies

**User Story:** As an organization admin, I want to configure how long audit logs are retained in the platform, so that I comply with regulatory requirements while managing storage costs.

#### Acceptance Criteria

1. THE organization settings SHALL provide a "Retention Policy" configuration within the Audit Export section.
2. THE Retention_Policy SHALL support configurable retention periods: 30, 60, 90, 180, 365 days, or indefinite.
3. WHEN the retention period expires for an audit log entry, THE platform SHALL automatically delete the entry from the platform database.
4. THE Retention_Policy SHALL default to 90 days for new organizations.
5. WHEN an admin changes the Retention_Policy to a shorter period, THE platform SHALL prompt for confirmation and warn that older entries will be permanently deleted.
6. THE Retention_Policy SHALL apply only to the platform's internal audit log storage and SHALL NOT affect data already exported to external Export_Destinations.

### Requirement 25: Audit Trail UI

**User Story:** As a platform user with admin privileges, I want to browse and filter audit logs within the platform UI, so that I can investigate security events and track changes without accessing external systems.

#### Acceptance Criteria

1. THE Audit_Trail_UI SHALL provide a dedicated page accessible from organization settings showing audit log entries in reverse chronological order.
2. THE Audit_Trail_UI SHALL support filtering by: date range, actor (user), action type, resource type, and resource ID.
3. THE Audit_Trail_UI SHALL support text search across event descriptions and resource identifiers.
4. THE Audit_Trail_UI SHALL display each entry with: timestamp, actor name and email, action description, resource type and name, and IP address.
5. WHEN a user clicks an audit entry, THE Audit_Trail_UI SHALL display a detail panel showing the full event payload including before/after values for change events.
6. THE Audit_Trail_UI SHALL paginate results with 50 entries per page and provide previous/next navigation.
7. THE Audit_Trail_UI SHALL provide a "Download CSV" action that exports the current filtered view as a CSV file.
8. THE Audit_Trail_UI SHALL be accessible only to users with "admin" role in the organization.

### Requirement 26: Audit Log API

**User Story:** As a platform integrator, I want REST API endpoints for querying audit logs, so that I can build custom integrations and dashboards.

#### Acceptance Criteria

1. THE API SHALL provide a `GET /api/v1/audit-logs` endpoint that returns paginated audit log entries for the organization with optional filters (actor, action, resource type, date range).
2. THE API SHALL provide a `GET /api/v1/audit-logs/{id}` endpoint that returns a single audit log entry with full event payload.
3. THE API SHALL provide a `GET /api/v1/audit-logs/export` endpoint that returns audit log entries in CSV format matching the applied filters.
4. THE API SHALL provide a `GET /api/v1/audit-export/destinations` endpoint that returns all configured Export_Destinations for the organization.
5. THE API SHALL provide a `POST /api/v1/audit-export/destinations` endpoint that creates a new Export_Destination.
6. THE API SHALL provide a `DELETE /api/v1/audit-export/destinations/{id}` endpoint that removes an Export_Destination.
7. IF an unauthenticated request is made to any audit log endpoint, THEN THE API SHALL return a 401 status code.
8. IF a non-admin user attempts to access audit log endpoints, THEN THE API SHALL return a 403 status code.

### Requirement 27: Promotion Pipeline API

**User Story:** As a platform integrator, I want REST API endpoints for managing environment promotions, so that CI/CD pipelines can automate the promotion workflow.

#### Acceptance Criteria

1. THE API SHALL provide a `POST /api/v1/workspaces/{id}/promote` endpoint that initiates a promotion from the current workspace to the target environment tier.
2. THE API SHALL provide a `GET /api/v1/promotions/{id}` endpoint that returns the status of a promotion including approval state and linked run IDs.
3. THE API SHALL provide a `POST /api/v1/promotions/{id}/approve` endpoint that records an approval from the authenticated user.
4. THE API SHALL provide a `POST /api/v1/promotions/{id}/reject` endpoint that records a rejection with a required reason field.
5. THE API SHALL provide a `GET /api/v1/workspaces/{id}/promotions` endpoint that returns the promotion history for a workspace.
6. IF a promotion is initiated on a workspace without a configured target environment workspace, THEN THE API SHALL return a 400 error with a descriptive message.
7. IF the authenticated user does not have reviewer permission for the target environment, THEN THE approve/reject endpoints SHALL return a 403 status code.

### Requirement 28: AI Chat API

**User Story:** As a platform integrator, I want REST API endpoints for the AI chat functionality, so that AI interactions can be integrated with external tools and workflows.

#### Acceptance Criteria

1. THE API SHALL provide a `POST /api/v1/ai/chat` endpoint that accepts a message, model provider selection, and optional workspace context, returning the AI response.
2. THE API SHALL provide a `GET /api/v1/ai/models` endpoint that returns available Model_Providers with their status (configured/unconfigured) for the current user.
3. THE API SHALL provide a `PUT /api/v1/ai/preferences` endpoint that saves the user's model preference at user or workspace level.
4. THE API SHALL provide a `GET /api/v1/ai/conversations/{workspaceId}` endpoint that returns the conversation history for the current user in a workspace.
5. THE API SHALL provide a `DELETE /api/v1/ai/conversations/{workspaceId}` endpoint that clears the conversation history for the current user in a workspace.
6. WHEN the AI chat request specifies a provider without a configured API key, THE API SHALL return a 400 error indicating the model is not available.
7. THE API SHALL stream AI responses using Server-Sent Events when the Accept header includes "text/event-stream".

### Requirement 29: SSO Authentication API

**User Story:** As a platform integrator, I want REST API endpoints for SSO configuration management, so that SSO setup can be automated for multiple organizations.

#### Acceptance Criteria

1. THE API SHALL provide a `GET /api/v1/sso/configuration` endpoint that returns the current SSO configuration for the organization (SAML or OIDC settings with secrets redacted).
2. THE API SHALL provide a `PUT /api/v1/sso/configuration` endpoint that creates or updates the SSO configuration.
3. THE API SHALL provide a `POST /api/v1/sso/test` endpoint that validates the SSO configuration by performing a test connection to the identity provider.
4. THE API SHALL provide a `GET /api/v1/sso/group-mappings` endpoint that returns all configured Group_Mappings.
5. THE API SHALL provide a `POST /api/v1/sso/group-mappings` endpoint that creates a new Group_Mapping.
6. THE API SHALL provide a `DELETE /api/v1/sso/group-mappings/{id}` endpoint that removes a Group_Mapping.
7. THE API SHALL provide a `POST /api/v1/auth/saml/callback` endpoint that processes the SAML assertion response from the identity provider.
8. THE API SHALL provide a `GET /api/v1/auth/oidc/callback` endpoint that processes the OIDC authorization code callback.
9. IF a non-admin user attempts to modify SSO configuration, THEN THE API SHALL return a 403 status code.

### Requirement 30: Cost Estimation API

**User Story:** As a platform integrator, I want REST API endpoints for accessing cost estimation data, so that cost information can be incorporated into automated approval workflows.

#### Acceptance Criteria

1. THE API SHALL provide a `GET /api/v1/runs/{runId}/cost-estimate` endpoint that returns the Cost_Breakdown for a completed plan.
2. THE API SHALL provide a `GET /api/v1/workspaces/{id}/cost-history` endpoint that returns historical cost estimates across recent runs for trend analysis.
3. THE API SHALL provide a `GET /api/v1/cost/pricing-status` endpoint that returns the status of the pricing data cache (last updated, coverage percentage, any missing resource types).
4. THE API SHALL provide a `POST /api/v1/cost/refresh-pricing` endpoint that forces a refresh of cached pricing data from the AWS Pricing API (admin only).
5. WHEN a cost estimate is unavailable for a run (pricing data missing), THE API SHALL return a 200 response with a status field set to "unavailable" and a reason field.
6. THE cost-estimate response SHALL include: totalMonthlyCost, previousMonthlyCost, deltaMonthlyCost, resources (array with address, resourceType, monthlyCost, and deltaType).
