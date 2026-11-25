# Requirements Document

## Introduction

This feature implements an enterprise-grade Organization and Identity & Access Management (IAM) system for the Terraform Validation Platform. It introduces multi-tenant organization isolation, a hierarchical resource model (Organization → Teams → Workspaces), role-based access control with granular workspace permissions, JWT-based authentication with refresh tokens, and dual deployment modes (local development vs. cloud production). The system enhances the existing partial auth entities (AppUser, Organization, OrganizationMember, Team, TeamMember, TeamWorkspaceAccess) and integrates permission enforcement across all existing API controllers.

## Glossary

- **Platform**: The Terraform Validation Platform .NET 8 backend application
- **Landing_Page**: The unauthenticated entry page of the frontend React application
- **Auth_Service**: The backend service responsible for user registration, login, JWT generation, and refresh token management
- **Permission_Service**: The backend service responsible for evaluating role-based and granular workspace permissions
- **Organization**: The top-level tenant entity that isolates all resources (teams, workspaces, runs, variables, state, VCS connections)
- **Org_Admin**: A user with the "admin" role on an Organization, granting full access to all resources and user management within that Organization
- **Team**: A grouping entity within an Organization representing a department, project, or environment boundary
- **Team_Manager**: A user with the "manager" role on a Team, able to manage workspaces and assign members within that Team
- **Operator**: A user with the "operator" role, able to trigger plans, apply changes, and manage variables within assigned workspaces
- **Viewer**: A user with the "viewer" role, granted read-only access to assigned workspaces
- **Workspace**: A Terraform workspace entity belonging to a Team within an Organization, containing runs, variables, state, and VCS connections
- **Refresh_Token**: A long-lived token stored server-side, used to obtain new JWT access tokens without re-authentication
- **Deployment_Mode**: A configuration setting ("local" or "cloud") that determines whether authentication and RBAC are enforced
- **Auth_Middleware**: The ASP.NET middleware pipeline component that validates JWT tokens and enforces deployment mode behavior
- **Org_Context_Header**: An HTTP header (X-Organization-Id) or JWT claim used to scope API requests to a specific Organization
- **Audit_Log**: A persistent record of authentication and authorization events (login, logout, permission changes, failed access attempts)
- **Rate_Limiter**: A middleware component that restricts the number of requests to authentication endpoints within a time window

## Requirements

### Requirement 1: Landing Page Entry Points

**User Story:** As a new or returning user, I want to see clear entry points on the landing page, so that I can either sign into my existing organization or create a new one.

#### Acceptance Criteria

1. WHEN an unauthenticated user navigates to the Landing_Page, THE Platform SHALL display two distinct actions: "Login" and "Create New Organization"
2. WHEN the user selects "Login", THE Platform SHALL display a login form requesting email and password
3. WHEN the user selects "Create New Organization", THE Platform SHALL display an organization creation form requesting organization name, organization slug, admin email, admin password, and admin full name
4. IF the user navigates to any protected route while unauthenticated, THEN THE Platform SHALL redirect the user to the Landing_Page

### Requirement 2: Organization Creation Flow

**User Story:** As a new administrator, I want to create an organization with my admin account in a single flow, so that I can immediately begin managing my team's infrastructure.

#### Acceptance Criteria

1. WHEN the user submits a valid organization creation form, THE Auth_Service SHALL create the Organization entity and the Org_Admin user in a single atomic transaction
2. WHEN the Organization is created, THE Auth_Service SHALL automatically assign the creating user the Org_Admin role on the new Organization
3. WHEN organization creation succeeds, THE Auth_Service SHALL return a JWT access token and a Refresh_Token scoped to the new Organization
4. IF the submitted organization slug already exists, THEN THE Auth_Service SHALL return a descriptive error indicating the slug is taken
5. IF the submitted admin email already exists, THEN THE Auth_Service SHALL return a descriptive error indicating the email is already registered
6. THE Auth_Service SHALL validate that the organization slug contains only lowercase alphanumeric characters and hyphens, is between 3 and 50 characters, and does not start or end with a hyphen
7. THE Auth_Service SHALL validate that the admin password is at least 8 characters and contains at least one uppercase letter, one lowercase letter, and one digit

### Requirement 3: Organization Hierarchy

**User Story:** As an organization administrator, I want a clear hierarchy of Organization → Teams → Workspaces, so that I can structure access control around departments, projects, or environments.

#### Acceptance Criteria

1. THE Platform SHALL enforce that every Team belongs to exactly one Organization
2. THE Platform SHALL enforce that every Workspace belongs to exactly one Team within an Organization
3. WHEN a Team is created, THE Platform SHALL associate the Team with the Organization of the creating user
4. WHEN a Workspace is created within a Team, THE Platform SHALL inherit the Organization context from the parent Team
5. THE Platform SHALL enforce that Workspace names are unique within a Team
6. THE Platform SHALL enforce that Team names are unique within an Organization

### Requirement 4: User Management

**User Story:** As an organization administrator or a user with "manage users" permission, I want to create, invite, assign, and deactivate users within my organization, so that I can control who has access to infrastructure resources.

#### Acceptance Criteria

1. WHEN an Org_Admin creates a new user, THE Auth_Service SHALL create the AppUser entity and add an OrganizationMember record linking the user to the Organization
2. WHEN an Org_Admin assigns a user to a Team, THE Auth_Service SHALL create a TeamMember record with the specified role
3. WHEN an Org_Admin deactivates a user, THE Auth_Service SHALL set the user's IsActive flag to false and invalidate all active Refresh_Tokens for that user
4. WHEN a user is removed from a Team, THE Platform SHALL delete the corresponding TeamMember record and revoke team-based workspace access for that user
5. IF a non-admin user without "manage users" permission attempts a user management operation, THEN THE Platform SHALL return a 403 Forbidden response
6. THE Platform SHALL allow Org_Admin users to update the organization-level role (admin, manager, operator, viewer) of any member within the Organization
7. WHEN a user is assigned to zero Teams, THE Platform SHALL restrict that user to organization-level views only, with no workspace access

### Requirement 5: Role-Based Access Control

**User Story:** As an organization administrator, I want to assign roles that control what actions users can perform, so that I can enforce the principle of least privilege across my organization.

#### Acceptance Criteria

1. THE Platform SHALL support four organization-level roles: Org_Admin, Team_Manager, Operator, and Viewer
2. WHEN a user has the Org_Admin role, THE Permission_Service SHALL grant full access to all resources within the Organization, including user management, team management, and all workspace operations
3. WHEN a user has the Team_Manager role on a Team, THE Permission_Service SHALL grant the user permission to manage workspaces within that Team and assign members to that Team
4. WHEN a user has the Operator role, THE Permission_Service SHALL grant the user permission to trigger plans, apply changes, and manage variables within assigned workspaces only
5. WHEN a user has the Viewer role, THE Permission_Service SHALL grant read-only access to runs, state, and variables within assigned workspaces only
6. IF a user attempts an action exceeding the permissions of the user's role, THEN THE Permission_Service SHALL deny the action and return a 403 Forbidden response with a descriptive error message

### Requirement 6: Granular Workspace Permissions

**User Story:** As a team manager, I want to assign fine-grained permissions per workspace per team, so that I can control exactly which operations each team can perform on each workspace.

#### Acceptance Criteria

1. THE Platform SHALL support the following granular workspace permissions: Read, Plan, Apply, Destroy, Variables, Settings, and Delete
2. WHEN a TeamWorkspaceAccess record is created, THE Permission_Service SHALL evaluate the granular permission flags (CanPlan, CanApply, CanDestroy, CanManageVariables, CanManageSettings, CanDelete) for authorization decisions
3. WHEN a user has Read permission on a Workspace, THE Permission_Service SHALL allow the user to view workspace details, runs, and state
4. WHEN a user has Plan permission on a Workspace, THE Permission_Service SHALL allow the user to trigger terraform plan operations
5. WHEN a user has Apply permission on a Workspace, THE Permission_Service SHALL allow the user to confirm and apply terraform changes
6. WHEN a user has Destroy permission on a Workspace, THE Permission_Service SHALL allow the user to destroy terraform-managed resources
7. WHEN a user has Variables permission on a Workspace, THE Permission_Service SHALL allow the user to create, update, and delete workspace variables
8. WHEN a user has Settings permission on a Workspace, THE Permission_Service SHALL allow the user to modify workspace configuration settings
9. WHEN a user has Delete permission on a Workspace, THE Permission_Service SHALL allow the user to delete the workspace
10. WHEN a user belongs to multiple Teams with access to the same Workspace, THE Permission_Service SHALL merge permissions by granting the union of all permission flags across those Teams

### Requirement 7: Deployment Modes

**User Story:** As a developer, I want the platform to support a local mode without authentication for development and testing, so that I can iterate quickly without managing credentials.

#### Acceptance Criteria

1. WHEN the Deployment_Mode is set to "local", THE Auth_Middleware SHALL bypass JWT validation and grant full access to all API endpoints
2. WHEN the Deployment_Mode is set to "cloud", THE Auth_Middleware SHALL require a valid JWT token on all protected API endpoints
3. WHEN the Deployment_Mode is set to "cloud", THE Auth_Middleware SHALL enforce organization-scoped data isolation and RBAC on every request
4. THE Platform SHALL read the Deployment_Mode from application configuration (environment variable or appsettings.json)
5. WHEN the Deployment_Mode is set to "local", THE Landing_Page SHALL skip the login screen and redirect directly to the workspace list

### Requirement 8: Data Isolation

**User Story:** As an organization administrator, I want complete data isolation between organizations, so that no user can access another organization's resources.

#### Acceptance Criteria

1. THE Platform SHALL filter all Workspace queries by the authenticated user's Organization context
2. THE Platform SHALL filter all Run queries by the authenticated user's Organization context
3. THE Platform SHALL filter all Variable queries by the authenticated user's Organization context
4. THE Platform SHALL filter all VCS connection queries by the authenticated user's Organization context
5. THE Platform SHALL filter all State queries by the authenticated user's Organization context
6. IF a user attempts to access a resource belonging to a different Organization, THEN THE Platform SHALL return a 404 Not Found response
7. THE Platform SHALL include the Organization identifier in all API endpoint filtering logic via the Org_Context_Header or JWT claim
8. WHEN a new Workspace is created, THE Platform SHALL set the OrganizationId field to the authenticated user's current Organization

### Requirement 9: JWT Authentication and Token Management

**User Story:** As a platform user, I want secure token-based authentication with automatic refresh, so that I can maintain my session without frequent re-authentication.

#### Acceptance Criteria

1. WHEN a user logs in successfully, THE Auth_Service SHALL issue a JWT access token with a 1-hour expiration and a Refresh_Token with a 7-day expiration
2. WHEN a valid Refresh_Token is submitted to the token refresh endpoint, THE Auth_Service SHALL issue a new JWT access token and a new Refresh_Token, and invalidate the old Refresh_Token
3. THE Auth_Service SHALL include the user ID, email, organization ID, and organization role as claims in the JWT access token
4. THE Auth_Service SHALL store Refresh_Tokens server-side with the associated user ID, expiration timestamp, and revocation status
5. WHEN a Refresh_Token is expired or revoked, THE Auth_Service SHALL reject the refresh request and return a 401 Unauthorized response
6. THE Auth_Service SHALL hash passwords using bcrypt with a minimum work factor of 12

### Requirement 10: Session and Security

**User Story:** As a security-conscious administrator, I want audit logging, rate limiting, and session management, so that I can monitor and protect authentication activity.

#### Acceptance Criteria

1. WHEN a user logs in, logs out, fails authentication, or has a token refreshed, THE Platform SHALL create an Audit_Log entry recording the event type, user ID, IP address, timestamp, and success/failure status
2. THE Rate_Limiter SHALL restrict authentication endpoints (login, register, token refresh) to a maximum of 10 requests per minute per IP address
3. IF the Rate_Limiter threshold is exceeded, THEN THE Platform SHALL return a 429 Too Many Requests response with a Retry-After header
4. WHEN an Org_Admin deactivates a user, THE Auth_Service SHALL revoke all active Refresh_Tokens for that user, forcing re-authentication on the next access token expiration
5. THE Auth_Service SHALL reject login attempts for users whose IsActive flag is set to false

### Requirement 11: Permission Enforcement Across Existing Controllers

**User Story:** As a platform operator, I want all existing API endpoints to enforce organization-scoped permissions, so that the RBAC model is consistently applied across the entire platform.

#### Acceptance Criteria

1. WHEN the Deployment_Mode is "cloud", THE WorkspacesController SHALL verify that the authenticated user has appropriate workspace permissions before executing any workspace operation
2. WHEN the Deployment_Mode is "cloud", THE RunsController SHALL verify that the authenticated user has Plan or Apply permission on the associated Workspace before triggering or applying a run
3. WHEN the Deployment_Mode is "cloud", THE WorkspaceVariablesController SHALL verify that the authenticated user has Variables permission on the associated Workspace before creating, updating, or deleting variables
4. WHEN the Deployment_Mode is "cloud", THE VcsController SHALL verify that the authenticated user has Settings permission on the associated Workspace before connecting, updating, or disconnecting VCS
5. WHEN the Deployment_Mode is "cloud", THE StateController SHALL verify that the authenticated user has Read permission on the associated Workspace before returning state data
6. WHEN the Deployment_Mode is "cloud", THE DriftController SHALL verify that the authenticated user has Plan permission on the associated Workspace before triggering drift detection

### Requirement 12: Frontend Organization Management Pages

**User Story:** As an organization administrator, I want dedicated management pages for users, teams, and permissions, so that I can administer my organization through the web interface.

#### Acceptance Criteria

1. WHEN an Org_Admin navigates to the user management page, THE Platform SHALL display a list of all organization members with their roles, team assignments, and active status
2. WHEN an Org_Admin navigates to the team management page, THE Platform SHALL display a list of all teams with member counts and workspace counts
3. WHEN an Org_Admin opens a team detail view, THE Platform SHALL display the team members, assigned workspaces, and granular permission settings for each workspace
4. THE Platform SHALL provide forms for creating users, creating teams, assigning users to teams, and configuring workspace permissions
5. WHEN a user without Org_Admin role navigates to the user management page, THE Platform SHALL display a 403 Forbidden message or redirect to the workspace list
6. THE Platform SHALL include an organization settings page accessible to Org_Admin users for viewing and updating organization name and slug

### Requirement 13: Frontend Authentication Flow Redesign

**User Story:** As a frontend user, I want a seamless authentication flow that handles login, organization creation, organization selection, and token refresh, so that I can access my organization's resources without friction.

#### Acceptance Criteria

1. WHEN the user logs in and belongs to multiple Organizations, THE Platform SHALL display an organization selector before navigating to the workspace list
2. WHEN the user logs in and belongs to exactly one Organization, THE Platform SHALL automatically select that Organization and navigate to the workspace list
3. WHEN the JWT access token expires, THE Platform SHALL automatically attempt a token refresh using the stored Refresh_Token before retrying the failed request
4. IF the token refresh fails, THEN THE Platform SHALL redirect the user to the Landing_Page
5. THE Platform SHALL store the selected Organization context in session storage and include the Organization identifier in all API requests via the Org_Context_Header
6. WHEN the user logs out, THE Platform SHALL clear the JWT access token, Refresh_Token, and Organization context from local and session storage
