# Implementation Plan: Organization IAM

## Overview

Implement a comprehensive Organization IAM system for the Terraform Validation Platform. The plan builds incrementally: domain entities and validators first, then auth service upgrades, middleware, API controllers, permission enforcement on existing controllers, and finally the frontend auth flow and admin pages. Each step wires into the previous one so there is no orphaned code.

## Tasks

- [x] 1. Domain layer: new entities and value objects
  - [x] 1.1 Create `RefreshToken` entity and `AuthAuditEntry` entity
    - Add `RefreshToken` class in `src/TerraformValidation.Domain/Entities/RefreshToken.cs` with properties: Id, UserId, TokenHash, ExpiresAt, CreatedAt, IsRevoked, RevokedAt, ReplacedByTokenHash, and navigation to AppUser
    - Add `AuthAuditEntry` class in `src/TerraformValidation.Domain/Entities/AuthAuditEntry.cs` with properties: Id, EventType, UserId, IpAddress, Timestamp, Success, Details
    - _Requirements: 9.4, 10.1_

  - [x] 1.2 Create `SlugValidator` and `PasswordValidator` value objects
    - Add `SlugValidator` in `src/TerraformValidation.Domain/ValueObjects/SlugValidator.cs` — validates lowercase alphanumeric + hyphens, 3–50 chars, no leading/trailing hyphen
    - Add `PasswordValidator` in `src/TerraformValidation.Domain/ValueObjects/PasswordValidator.cs` — validates ≥8 chars, at least one uppercase, one lowercase, one digit
    - _Requirements: 2.6, 2.7_

  - [ ]* 1.3 Write property test for slug validation
    - **Property 2: Slug validation**
    - **Validates: Requirements 2.6**
    - Add test in `tests/TerraformValidation.PropertyTests/` using FsCheck: generate random strings and verify `SlugValidator.IsValid` matches the specification

  - [ ]* 1.4 Write property test for password validation
    - **Property 3: Password validation**
    - **Validates: Requirements 2.7**
    - Add test in `tests/TerraformValidation.PropertyTests/` using FsCheck: generate random strings and verify `PasswordValidator.IsValid` matches the specification

  - [x] 1.5 Add EF Core configurations for new entities and update existing configurations
    - Add `RefreshTokenConfiguration` and `AuthAuditEntryConfiguration` in `src/TerraformValidation.Infrastructure/Persistence/Configurations/`
    - Add unique index on `Team(OrganizationId, Name)` in `AuthConfigurations.cs`
    - Add unique index on `Workspace(TeamId, Name)` in `WorkspaceEntityConfiguration.cs`
    - Register `RefreshToken` and `AuthAuditEntry` DbSets in `PlatformDbContext`
    - Add `Team` navigation property to `WorkspaceEntity`
    - _Requirements: 3.5, 3.6, 9.4_

  - [x] 1.6 Generate EF Core migration for new entities and schema changes
    - Run `dotnet ef migrations add AddIamEntities` to create the migration
    - _Requirements: 9.4, 3.5, 3.6_

- [x] 2. Checkpoint — Ensure domain layer compiles and migration is valid
  - Ensure all tests pass, ask the user if questions arise.

- [x] 3. Auth service upgrades: bcrypt, org creation, refresh tokens
  - [x] 3.1 Replace SHA256 password hashing with bcrypt in `AuthService`
    - Add `BCrypt.Net-Next` NuGet package to `TerraformValidation.Infrastructure`
    - Replace `HashPassword` and `VerifyPassword` methods with bcrypt (work factor 12)
    - _Requirements: 9.6_

  - [ ]* 3.2 Write property test for bcrypt password hashing round-trip
    - **Property 13: Bcrypt password hashing round-trip**
    - **Validates: Requirements 9.6**
    - Generate random password strings → hash → verify same password matches, different password does not

  - [x] 3.3 Implement `CreateOrganizationAsync` in `AuthService`
    - Validate slug via `SlugValidator`, password via `PasswordValidator`
    - Check for duplicate slug and duplicate email
    - Create `Organization`, `AppUser`, and `OrganizationMember` (role=admin) in a single transaction
    - Return JWT with `org_id` and `org_role` claims, plus a refresh token
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6, 2.7_

  - [ ]* 3.4 Write property test for organization creation atomicity
    - **Property 1: Organization creation atomicity**
    - **Validates: Requirements 2.1, 2.2, 2.3**
    - Generate valid org creation inputs → verify both org and admin member are created or neither

  - [x] 3.5 Implement refresh token generation, rotation, and revocation in `AuthService`
    - Add `GenerateRefreshTokenAsync(userId)` — creates a `RefreshToken` entity with SHA256-hashed token, 7-day expiry
    - Add `RefreshTokenAsync(refreshToken)` — validates, rotates (revoke old, issue new pair), returns new JWT + refresh token
    - Add `RevokeUserTokensAsync(userId)` — revokes all refresh tokens for a user
    - Reduce JWT expiration from 24h to 1h in `GenerateToken`
    - Update `LoginAsync` to return refresh token and org list
    - _Requirements: 9.1, 9.2, 9.4, 9.5_

  - [ ]* 3.6 Write property test for refresh token rotation
    - **Property 12: Refresh token rotation**
    - **Validates: Requirements 9.2**
    - Generate refresh tokens → submit for rotation → verify old revoked, new issued with 7-day expiry

  - [ ]* 3.7 Write property test for JWT claims and expiry correctness
    - **Property 11: JWT claims and expiry correctness**
    - **Validates: Requirements 9.1, 9.3**
    - Generate random user/org data → create JWT → decode and verify sub, email, org_id, org_role claims and ~1h expiry

- [x] 4. Audit logging and rate limiting
  - [x] 4.1 Implement `AuditLogger` service for auth events
    - Create `AuditLogger` in `src/TerraformValidation.Infrastructure/Auth/AuditLogger.cs`
    - Log login success, login failure, logout, token refresh, permission denied events as `AuthAuditEntry` records
    - Integrate into `AuthService` login, refresh, and revocation flows
    - _Requirements: 10.1_

  - [ ]* 4.2 Write property test for auth audit logging completeness
    - **Property 14: Auth audit logging completeness**
    - **Validates: Requirements 10.1**
    - Generate random auth events → verify `AuthAuditEntry` created with correct EventType, UserId, IpAddress, Timestamp, Success

  - [x] 4.3 Implement `RateLimiter` middleware for auth endpoints
    - Create rate limiter using ASP.NET Core's built-in rate limiting or a Redis-backed approach
    - Apply to login, register, and refresh endpoints: 10 req/min/IP
    - Return 429 with `Retry-After` header when exceeded
    - _Requirements: 10.2, 10.3_

  - [ ]* 4.4 Write property test for rate limiter correctness
    - **Property 15: Rate limiter correctness**
    - **Validates: Requirements 10.2, 10.3**
    - Generate random request counts per IP → verify first 10 allowed, rest rejected with 429

- [x] 5. Checkpoint — Ensure auth service and audit/rate limiting compile and tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [x] 6. Middleware: deployment mode, JWT auth, and org scope
  - [x] 6.1 Implement `DeploymentModeMiddleware`
    - Create in `src/TerraformValidation.Api/Middleware/DeploymentModeMiddleware.cs`
    - Read `Platform:DeploymentMode` from configuration
    - In "local" mode: set synthetic admin identity on `HttpContext.User`, bypass JWT validation
    - In "cloud" mode: pass through to JWT middleware
    - _Requirements: 7.1, 7.2, 7.4_

  - [x] 6.2 Implement `OrgScopeMiddleware`
    - Create in `src/TerraformValidation.Api/Middleware/OrgScopeMiddleware.cs`
    - Extract org ID from JWT `org_id` claim or `X-Organization-Id` header
    - Store in `HttpContext.Items["OrgId"]`
    - Return 400 if missing in cloud mode
    - _Requirements: 7.3, 8.7_

  - [x] 6.3 Register middleware in `Program.cs`
    - Add `DeploymentModeMiddleware`, JWT authentication, `OrgScopeMiddleware` to the pipeline in correct order
    - Configure JWT bearer authentication with existing secret
    - _Requirements: 7.1, 7.2, 7.3_

- [x] 7. API controllers: auth, organization, and team management
  - [x] 7.1 Extend `AuthController` with org creation, refresh, and logout endpoints
    - Add `POST /api/v1/auth/organizations` — org creation flow using `AuthService.CreateOrganizationAsync`
    - Add `POST /api/v1/auth/refresh` — token refresh endpoint
    - Add `POST /api/v1/auth/logout` — revoke refresh token
    - Modify login to return refresh token and org list
    - Apply rate limiting attribute to login, register, refresh
    - _Requirements: 2.1, 2.3, 9.1, 9.2, 10.2_

  - [x] 7.2 Create `OrganizationController`
    - Create in `src/TerraformValidation.Api/Controllers/OrganizationController.cs`
    - `GET /api/v1/organizations` — list user's organizations
    - `GET /api/v1/organizations/{orgId}` — get org details
    - `PUT /api/v1/organizations/{orgId}` — update org name/slug (admin only)
    - `GET /api/v1/organizations/{orgId}/members` — list org members
    - `POST /api/v1/organizations/{orgId}/members` — add member (admin only)
    - `PUT /api/v1/organizations/{orgId}/members/{userId}` — update member role (admin only)
    - `DELETE /api/v1/organizations/{orgId}/members/{userId}` — deactivate/remove member (admin only)
    - _Requirements: 4.1, 4.2, 4.3, 4.5, 4.6, 12.1_

  - [x] 7.3 Create `TeamController`
    - Create in `src/TerraformValidation.Api/Controllers/TeamController.cs`
    - `POST /api/v1/teams` — create team (sets OrganizationId from context)
    - `GET /api/v1/teams` — list teams in current org
    - `GET /api/v1/teams/{teamId}` — get team details with members and workspace access
    - `PUT /api/v1/teams/{teamId}` — update team
    - `DELETE /api/v1/teams/{teamId}` — delete team
    - `POST /api/v1/teams/{teamId}/members` — add team member
    - `DELETE /api/v1/teams/{teamId}/members/{userId}` — remove team member
    - `POST /api/v1/teams/{teamId}/workspaces` — assign workspace access with granular permissions
    - `PUT /api/v1/teams/{teamId}/workspaces/{workspaceId}` — update workspace permissions
    - `DELETE /api/v1/teams/{teamId}/workspaces/{workspaceId}` — revoke workspace access
    - _Requirements: 3.1, 3.2, 3.3, 3.5, 3.6, 4.2, 4.4, 6.1, 6.2, 12.2, 12.3, 12.4_

  - [ ]* 7.4 Write property test for hierarchy org inheritance
    - **Property 4: Hierarchy org inheritance**
    - **Validates: Requirements 3.3, 3.4**
    - Generate team/workspace creation sequences → verify OrganizationId inheritance from parent

  - [ ]* 7.5 Write property test for user deactivation revokes all refresh tokens
    - **Property 5: User deactivation revokes all refresh tokens**
    - **Validates: Requirements 4.3, 10.4**
    - Generate users with random refresh token counts → deactivate → verify all revoked and IsActive=false

  - [ ]* 7.6 Write property test for team removal revokes workspace access
    - **Property 6: Team removal revokes workspace access**
    - **Validates: Requirements 4.4**
    - Generate team memberships with workspace access → remove from team → verify access revoked

- [x] 8. Checkpoint — Ensure controllers compile and new endpoints are wired
  - Ensure all tests pass, ask the user if questions arise.

- [x] 9. Permission service upgrades and enforcement on existing controllers
  - [x] 9.1 Fix `PermissionService.GetWorkspaceAccessAsync` to merge permissions across all team memberships
    - Replace `FirstOrDefaultAsync` with fetching all `TeamWorkspaceAccess` records and merging flags as union (logical OR)
    - Add `HasOrgPermissionAsync(userId, orgId, requiredRole)` for org-level checks
    - Add `HasTeamPermissionAsync(userId, teamId, requiredRole)` for team-level checks
    - _Requirements: 6.10, 5.2, 5.3_

  - [ ]* 9.2 Write property test for multi-team permission merge
    - **Property 9: Multi-team permission merge is union**
    - **Validates: Requirements 6.10**
    - Generate N TeamWorkspaceAccess records for same workspace → verify merged = OR of all flags

  - [ ]* 9.3 Write property test for role-based permission boundaries
    - **Property 7: Role-based permission boundaries**
    - **Validates: Requirements 4.5, 5.2, 5.3, 5.4, 5.5, 5.6**
    - Generate random user/role/action combinations → verify PermissionService grants/denies correctly per role

  - [ ]* 9.4 Write property test for granular permission flag evaluation
    - **Property 8: Granular permission flag evaluation**
    - **Validates: Requirements 6.2, 6.3, 6.4, 6.5, 6.6, 6.7, 6.8, 6.9**
    - Generate random TeamWorkspaceAccess flag combinations → verify CanAsync matches flags

  - [ ]* 9.5 Write property test for zero-team user has no workspace access
    - **Property 16: Zero-team user has no workspace access**
    - **Validates: Requirements 4.7**
    - Generate users with zero team memberships (non-admin) → verify CanAsync returns false for every workspace/action

  - [x] 9.6 Add permission enforcement to `WorkspacesController`
    - In cloud mode, call `PermissionService.CanAsync` before each workspace operation
    - Filter workspace queries by org context from `HttpContext.Items["OrgId"]`
    - Return 403 on permission denial, 404 on cross-org access
    - _Requirements: 11.1, 8.1_

  - [x] 9.7 Add permission enforcement to `RunsController`
    - Verify Plan or Apply permission on associated workspace before triggering or applying a run
    - Filter run queries by org context
    - _Requirements: 11.2, 8.2_

  - [x] 9.8 Add permission enforcement to `WorkspaceVariablesController`
    - Verify Variables permission before creating, updating, or deleting variables
    - Filter variable queries by org context
    - _Requirements: 11.3, 8.3_

  - [x] 9.9 Add permission enforcement to `VcsController`
    - Verify Settings permission before connecting, updating, or disconnecting VCS
    - Filter VCS queries by org context
    - _Requirements: 11.4, 8.4_

  - [x] 9.10 Add permission enforcement to `StateController`
    - Verify Read permission before returning state data
    - Filter state queries by org context
    - _Requirements: 11.5, 8.5_

  - [x] 9.11 Add permission enforcement to `DriftController`
    - Verify Plan permission before triggering drift detection
    - Filter drift queries by org context
    - _Requirements: 11.6_

  - [ ]* 9.12 Write property test for organization data isolation
    - **Property 10: Organization data isolation**
    - **Validates: Requirements 8.1, 8.2, 8.3, 8.4, 8.5, 8.6**
    - Generate resources in two orgs → query from each → verify isolation (404 for cross-org access)

- [x] 10. Checkpoint — Ensure permission enforcement compiles and all backend tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [x] 11. Frontend: authentication flow redesign
  - [x] 11.1 Create `LandingPage` component
    - Create in `packages/frontend/src/pages/LandingPage.tsx` with login form and "Create Organization" button
    - In local mode, auto-redirect to workspace list
    - Add route in app router
    - _Requirements: 1.1, 1.2, 1.3, 7.5_

  - [x] 11.2 Create organization creation form on `LandingPage`
    - Add form fields: org name, slug, admin email, password, full name
    - Call `POST /api/v1/auth/organizations` on submit
    - Display validation errors (slug taken, email exists, weak password, invalid slug)
    - _Requirements: 1.3, 2.4, 2.5, 2.6, 2.7_

  - [x] 11.3 Create `OrgSelectorPage` component
    - Create in `packages/frontend/src/pages/OrgSelectorPage.tsx`
    - Show after login when user belongs to multiple orgs
    - Auto-select and navigate when user belongs to exactly one org
    - _Requirements: 13.1, 13.2_

  - [x] 11.4 Update `AuthContext` with refresh token handling and auto-refresh
    - Store refresh token in memory or secure storage
    - On 401 response, attempt token refresh via `POST /api/v1/auth/refresh` before retrying
    - On refresh failure, redirect to landing page
    - Clear all tokens and org context on logout
    - _Requirements: 13.3, 13.4, 13.6_

  - [x] 11.5 Update `OrgContext` with API-driven org list and session storage
    - Replace hardcoded org list with org list from login response
    - Store selected org ID in session storage
    - Include `X-Organization-Id` header in all API requests via the API client
    - _Requirements: 13.5_

  - [x] 11.6 Update API client to include org header and handle 401 refresh
    - Modify `packages/frontend/src/api/client.ts` to attach `X-Organization-Id` header
    - Add interceptor for 401 responses to trigger token refresh
    - _Requirements: 13.3, 13.5_

  - [x] 11.7 Add unauthenticated route guard
    - Redirect unauthenticated users to landing page for all protected routes
    - _Requirements: 1.4_

- [-] 12. Frontend: admin management pages
  - [x] 12.1 Create `UserManagementPage`
    - Create in `packages/frontend/src/pages/UserManagementPage.tsx`
    - List all org members with roles, team assignments, active status
    - Forms for creating users and updating roles
    - Admin-only access; show 403 or redirect for non-admins
    - _Requirements: 12.1, 12.4, 12.5_

  - [x] 12.2 Create `TeamManagementPage`
    - Create in `packages/frontend/src/pages/TeamManagementPage.tsx`
    - List all teams with member counts and workspace counts
    - Team detail view with members, assigned workspaces, and granular permission settings
    - Forms for creating teams, assigning users, configuring workspace permissions
    - _Requirements: 12.2, 12.3, 12.4_

  - [x] 12.3 Create `OrgSettingsPage`
    - Create in `packages/frontend/src/pages/OrgSettingsPage.tsx`
    - Admin-only page for viewing and updating org name and slug
    - _Requirements: 12.6_

  - [x] 12.4 Add navigation links for admin pages in app shell
    - Add sidebar/nav links for User Management, Team Management, and Org Settings
    - Show links only for Org_Admin users
    - _Requirements: 12.1, 12.2, 12.6_

- [x] 13. Final checkpoint — Ensure all tests pass and feature is fully wired
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation
- Property tests validate universal correctness properties from the design document using FsCheck
- The existing test projects (`tests/TerraformValidation.PropertyTests/`, `tests/TerraformValidation.UnitTests/`) are used for new tests
- All backend code is C# / .NET 8; frontend is React + TypeScript
