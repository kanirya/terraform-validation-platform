# Design Document: Organization IAM

## Overview

This design implements a comprehensive Organization Identity & Access Management (IAM) system for the Terraform Validation Platform. The system builds on existing partial entities (`AppUser`, `Organization`, `OrganizationMember`, `Team`, `TeamMember`, `TeamWorkspaceAccess`) and introduces:

- A dual deployment mode (local/cloud) that toggles authentication and RBAC enforcement
- JWT access tokens (1h) with server-side refresh tokens (7d) and bcrypt password hashing
- An organization creation flow that atomically creates the org + admin user
- A hierarchical resource model: Organization → Teams → Workspaces with strict data isolation
- A `PermissionService` that evaluates role-based (admin/manager/operator/viewer) and granular workspace permissions (Read/Plan/Apply/Destroy/Variables/Settings/Delete), merging permissions across multiple team memberships
- Permission enforcement middleware integrated into all existing API controllers
- Frontend auth flow redesign: landing page, org selector, token refresh, and admin management pages

The architecture follows the existing Clean Architecture layering: Domain entities and value objects → Infrastructure services and persistence → API controllers and middleware → React frontend.

## Architecture

```mermaid
graph TB
    subgraph Frontend["React Frontend"]
        LP[Landing Page]
        OrgSel[Org Selector]
        AuthCtx[AuthContext + OrgContext]
        AdminPages[Admin Pages: Users/Teams/Permissions]
        ApiClient[API Client with Token Refresh]
    end

    subgraph API["ASP.NET API Layer"]
        AuthCtrl[AuthController]
        OrgCtrl[OrganizationController]
        TeamCtrl[TeamController]
        ExistingCtrl[Existing Controllers]
        DeployMiddleware[DeploymentModeMiddleware]
        AuthMiddleware[JWT Auth Middleware]
        OrgScopeMiddleware[OrgScopeMiddleware]
    end

    subgraph Infrastructure["Infrastructure Layer"]
        AuthSvc[AuthService]
        PermSvc[PermissionService]
        RateLimiter[RateLimiter]
        AuditLogger[AuditLogger]
        DbCtx[PlatformDbContext]
    end

    subgraph Domain["Domain Layer"]
        AppUser[AppUser]
        Org[Organization]
        OrgMember[OrganizationMember]
        Team[Team]
        TeamMember[TeamMember]
        TWA[TeamWorkspaceAccess]
        RefreshToken[RefreshToken]
        AuditLog[AuditLogEntry]
    end

    LP --> AuthCtrl
    OrgSel --> AuthCtrl
    ApiClient --> DeployMiddleware
    DeployMiddleware -->|local: bypass| ExistingCtrl
    DeployMiddleware -->|cloud: enforce| AuthMiddleware
    AuthMiddleware --> OrgScopeMiddleware
    OrgScopeMiddleware --> ExistingCtrl
    OrgScopeMiddleware --> OrgCtrl
    OrgScopeMiddleware --> TeamCtrl
    ExistingCtrl --> PermSvc
    AuthCtrl --> AuthSvc
    AuthSvc --> DbCtx
    PermSvc --> DbCtx
    DbCtx --> AppUser
    DbCtx --> Org
    DbCtx --> RefreshToken
```

### Deployment Mode Flow

```mermaid
flowchart LR
    Request --> DeployMiddleware
    DeployMiddleware -->|"mode=local"| BypassAuth["Bypass Auth → Full Access"]
    DeployMiddleware -->|"mode=cloud"| JWTValidation["Validate JWT"]
    JWTValidation -->|valid| OrgScope["Extract Org from JWT/Header"]
    JWTValidation -->|invalid| 401["401 Unauthorized"]
    OrgScope --> PermCheck["PermissionService.CanAsync()"]
    PermCheck -->|allowed| Controller
    PermCheck -->|denied| 403["403 Forbidden"]
```

## Components and Interfaces

### 1. Domain Entities (Modifications & Additions)

**Modified: `AppUser`** — No structural changes needed. Existing fields (`Id`, `Email`, `PasswordHash`, `FullName`, `IsActive`, navigation properties) are sufficient.

**Modified: `Organization`** — No structural changes needed.

**Modified: `WorkspaceEntity`** — Make `OrganizationId` and `TeamId` required (non-nullable) in cloud mode. Add navigation to `Team`.

**New: `RefreshToken`** — Server-side refresh token entity.

**New: `AuthAuditEntry`** — Authentication/authorization audit log entry (separate from existing `AuditEntry` which tracks run/pipeline events).

### 2. Infrastructure Services

**Modified: `AuthService`**
- Replace SHA256 password hashing with bcrypt (work factor 12)
- Add `CreateOrganizationAsync(orgName, slug, email, password, fullName)` — atomic org + admin creation
- Add `RefreshTokenAsync(refreshToken)` — validate, rotate, and issue new token pair
- Add `RevokeUserTokensAsync(userId)` — invalidate all refresh tokens for a user
- Reduce JWT expiration from 24h to 1h
- Add `manager` role to JWT claims

**Modified: `PermissionService`**
- Fix `GetWorkspaceAccessAsync` to merge permissions across all team memberships (union of flags) instead of picking the first match
- Add `HasOrgPermissionAsync(userId, orgId, requiredRole)` for org-level checks
- Add `HasTeamPermissionAsync(userId, teamId, requiredRole)` for team-level checks

**New: `DeploymentModeMiddleware`** — Reads `Platform:DeploymentMode` from config. In "local" mode, sets a synthetic admin identity on `HttpContext.User` and skips JWT validation. In "cloud" mode, passes through to standard JWT middleware.

**New: `OrgScopeMiddleware`** — Extracts organization ID from JWT `org_id` claim or `X-Organization-Id` header. Stores it in `HttpContext.Items["OrgId"]` for downstream use. Returns 400 if missing in cloud mode.

### 3. API Controllers

**Modified: `AuthController`**
- Add `POST /api/v1/auth/organizations` — organization creation flow
- Add `POST /api/v1/auth/refresh` — token refresh endpoint
- Add `POST /api/v1/auth/logout` — revoke refresh token
- Modify login to return refresh token and org list
- Apply rate limiting (10 req/min/IP) to login, register, refresh

**New: `OrganizationController`** (`/api/v1/organizations`)
- `GET /` — list user's organizations
- `GET /{orgId}` — get org details
- `PUT /{orgId}` — update org name/slug (admin only)
- `GET /{orgId}/members` — list org members
- `POST /{orgId}/members` — add member
- `PUT /{orgId}/members/{userId}` — update member role
- `DELETE /{orgId}/members/{userId}` — deactivate/remove member

**New: `TeamController`** (`/api/v1/teams`)
- `POST /` — create team
- `GET /` — list teams in current org
- `GET /{teamId}` — get team details with members and workspace access
- `PUT /{teamId}` — update team
- `DELETE /{teamId}` — delete team
- `POST /{teamId}/members` — add team member
- `DELETE /{teamId}/members/{userId}` — remove team member
- `POST /{teamId}/workspaces` — assign workspace access with granular permissions
- `PUT /{teamId}/workspaces/{workspaceId}` — update workspace permissions
- `DELETE /{teamId}/workspaces/{workspaceId}` — revoke workspace access

**Modified: Existing Controllers** — Each controller action in cloud mode calls `PermissionService.CanAsync()` with the appropriate action string before executing. Returns 403 on denial, 404 if workspace belongs to different org.

### 4. Frontend Components

**Modified: `AuthContext`** — Add refresh token storage, auto-refresh on 401, org context integration.

**Modified: `OrgContext`** — Replace hardcoded org list with API-driven org list from login response. Store selected org ID in session storage and include as `X-Organization-Id` header.

**New: `LandingPage`** — Login form + "Create Organization" button. In local mode, auto-redirect to workspace list.

**New: `OrgSelectorPage`** — Shown after login when user belongs to multiple orgs.

**New: `UserManagementPage`** — Admin-only page listing org members with role editing and deactivation.

**New: `TeamManagementPage`** — Admin-only page listing teams with member/workspace management.

**New: `OrgSettingsPage`** — Admin-only page for org name/slug editing.

## Data Models

### New Entity: RefreshToken

```csharp
public class RefreshToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = null!;  // SHA256 hash of the token
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool IsRevoked { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? ReplacedByTokenHash { get; set; }  // For rotation tracking

    // Navigation
    public AppUser User { get; set; } = null!;
}
```

### New Entity: AuthAuditEntry

```csharp
public class AuthAuditEntry
{
    public Guid Id { get; set; }
    public string EventType { get; set; } = null!;  // "login", "logout", "login_failed", "token_refresh", "permission_denied"
    public Guid? UserId { get; set; }
    public string? IpAddress { get; set; }
    public DateTime Timestamp { get; set; }
    public bool Success { get; set; }
    public string? Details { get; set; }  // JSON with additional context
}
```

### Modified Entity: WorkspaceEntity

Add required navigation and enforce org/team association:

```csharp
// Add navigation property
public Team? Team { get; set; }
```

### Slug Validation Value Object

```csharp
public static class SlugValidator
{
    private static readonly Regex SlugPattern = new(@"^[a-z0-9]([a-z0-9-]{1,48}[a-z0-9])?$");

    public static bool IsValid(string slug)
        => !string.IsNullOrEmpty(slug)
           && slug.Length >= 3
           && slug.Length <= 50
           && SlugPattern.IsMatch(slug);
}
```

### Password Validation

```csharp
public static class PasswordValidator
{
    public static bool IsValid(string password)
        => password.Length >= 8
           && password.Any(char.IsUpper)
           && password.Any(char.IsLower)
           && password.Any(char.IsDigit);
}
```

### Permission Merge Logic

When a user belongs to multiple teams with access to the same workspace, permissions are merged as a union:

```csharp
// Pseudocode for permission merge
mergedAccess.CanPlan     = teamAccesses.Any(a => a.CanPlan);
mergedAccess.CanApply    = teamAccesses.Any(a => a.CanApply);
mergedAccess.CanDestroy  = teamAccesses.Any(a => a.CanDestroy);
mergedAccess.CanManageVariables = teamAccesses.Any(a => a.CanManageVariables);
mergedAccess.CanManageSettings  = teamAccesses.Any(a => a.CanManageSettings);
mergedAccess.CanDelete   = teamAccesses.Any(a => a.CanDelete);
```

### EF Core Configuration Additions

```csharp
// RefreshToken configuration
b.ToTable("refresh_tokens");
b.HasKey(e => e.Id);
b.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId);
b.HasIndex(e => e.TokenHash).IsUnique();
b.HasIndex(e => new { e.UserId, e.IsRevoked });

// AuthAuditEntry configuration
b.ToTable("auth_audit_log");
b.HasKey(e => e.Id);
b.HasIndex(e => e.Timestamp);
b.HasIndex(e => e.UserId);
b.HasIndex(e => e.EventType);

// Team unique name per org
b.HasIndex(e => new { e.OrganizationId, e.Name }).IsUnique();

// Workspace unique name per team (add to WorkspaceEntityConfiguration)
b.HasIndex(e => new { e.TeamId, e.Name }).IsUnique();
```


## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Organization creation atomicity

*For any* valid organization creation input (valid slug, valid email, valid password), calling `CreateOrganizationAsync` SHALL either create both the Organization entity and an OrganizationMember with role "admin" for the creating user, or create neither. After a successful creation, the returned JWT SHALL contain the new organization's ID as the `org_id` claim and the user's ID as the `sub` claim.

**Validates: Requirements 2.1, 2.2, 2.3**

### Property 2: Slug validation

*For any* string, `SlugValidator.IsValid` SHALL return true if and only if the string contains only lowercase alphanumeric characters and hyphens, has length between 3 and 50 inclusive, and does not start or end with a hyphen.

**Validates: Requirements 2.6**

### Property 3: Password validation

*For any* string, `PasswordValidator.IsValid` SHALL return true if and only if the string has length ≥ 8 and contains at least one uppercase letter, at least one lowercase letter, and at least one digit.

**Validates: Requirements 2.7**

### Property 4: Hierarchy org inheritance

*For any* team created within an organization, the team's `OrganizationId` SHALL equal the creating user's organization ID. *For any* workspace created within a team, the workspace's `OrganizationId` SHALL equal the parent team's `OrganizationId`.

**Validates: Requirements 3.3, 3.4**

### Property 5: User deactivation revokes all refresh tokens

*For any* active user with one or more valid refresh tokens, deactivating that user SHALL set `IsActive` to false and set `IsRevoked` to true on every refresh token belonging to that user.

**Validates: Requirements 4.3, 10.4**

### Property 6: Team removal revokes workspace access

*For any* user who is a member of a team with workspace access records, removing that user from the team SHALL delete the TeamMember record, and the user SHALL no longer have access to workspaces that were only accessible via that team.

**Validates: Requirements 4.4**

### Property 7: Role-based permission boundaries

*For any* user with role R in an organization and *for any* action A on any resource within that organization, `PermissionService` SHALL grant access if and only if A is within the allowed actions for role R: Org_Admin may perform all actions; Team_Manager may manage workspaces and members within their teams; Operator may plan, apply, and manage variables on assigned workspaces; Viewer may only read assigned workspaces. Any action exceeding the role's permissions SHALL be denied with 403.

**Validates: Requirements 4.5, 5.2, 5.3, 5.4, 5.5, 5.6**

### Property 8: Granular permission flag evaluation

*For any* `TeamWorkspaceAccess` record and *for any* action in {read, plan, apply, destroy, variables, settings, delete}, `PermissionService.CanAsync` SHALL return true if and only if the corresponding permission flag (`CanPlan`, `CanApply`, `CanDestroy`, `CanManageVariables`, `CanManageSettings`, `CanDelete`) is true on that record. Read access SHALL be granted for any non-null access record.

**Validates: Requirements 6.2, 6.3, 6.4, 6.5, 6.6, 6.7, 6.8, 6.9**

### Property 9: Multi-team permission merge is union

*For any* user belonging to N teams (N ≥ 2) that all have `TeamWorkspaceAccess` records for the same workspace, the effective permission for each flag SHALL equal the logical OR across all N records. That is, `mergedCanPlan = team1.CanPlan || team2.CanPlan || ... || teamN.CanPlan`, and similarly for all other flags.

**Validates: Requirements 6.10**

### Property 10: Organization data isolation

*For any* two distinct organizations A and B, and *for any* resource (workspace, run, variable, VCS connection, state) belonging to organization A, a user authenticated in organization B SHALL receive a 404 response when attempting to access that resource. Query results SHALL never include resources from a different organization.

**Validates: Requirements 8.1, 8.2, 8.3, 8.4, 8.5, 8.6**

### Property 11: JWT claims and expiry correctness

*For any* successful authentication (login or org creation), the generated JWT SHALL contain claims for `sub` (user ID), `email`, `org_id` (organization ID), and `org_role` (organization role), and the token's expiration SHALL be approximately 1 hour from issuance.

**Validates: Requirements 9.1, 9.3**

### Property 12: Refresh token rotation

*For any* valid, non-expired, non-revoked refresh token, submitting it to the refresh endpoint SHALL return a new JWT access token and a new refresh token, and SHALL mark the original refresh token as revoked. The new refresh token SHALL have a 7-day expiration.

**Validates: Requirements 9.2**

### Property 13: Bcrypt password hashing round-trip

*For any* password string, hashing it with `AuthService` (bcrypt, work factor ≥ 12) and then verifying the same password against the stored hash SHALL return true. Verifying a different password SHALL return false.

**Validates: Requirements 9.6**

### Property 14: Auth audit logging completeness

*For any* authentication event (login success, login failure, logout, token refresh), the system SHALL create an `AuthAuditEntry` with the correct `EventType`, `UserId`, `IpAddress`, `Timestamp`, and `Success` flag.

**Validates: Requirements 10.1**

### Property 15: Rate limiter correctness

*For any* IP address making N requests to an auth endpoint within a 1-minute window, the first 10 requests SHALL be allowed and any request where N > 10 SHALL be rejected with a 429 status.

**Validates: Requirements 10.2, 10.3**

### Property 16: Zero-team user has no workspace access

*For any* user who is an organization member but belongs to zero teams (and is not an Org_Admin), `PermissionService.CanAsync` SHALL return false for every workspace and every action.

**Validates: Requirements 4.7**

## Error Handling

| Scenario | HTTP Status | Error Code | Description |
|---|---|---|---|
| Missing/invalid JWT in cloud mode | 401 | `UNAUTHORIZED` | Token missing, expired, or malformed |
| Expired refresh token | 401 | `TOKEN_EXPIRED` | Refresh token has expired |
| Revoked refresh token | 401 | `TOKEN_REVOKED` | Refresh token was revoked |
| Insufficient permissions | 403 | `FORBIDDEN` | User lacks required role or workspace permission |
| Cross-org resource access | 404 | `NOT_FOUND` | Resource not found (masks existence from other orgs) |
| Duplicate org slug | 400 | `SLUG_TAKEN` | Organization slug already exists |
| Duplicate email | 400 | `EMAIL_EXISTS` | Email already registered |
| Invalid slug format | 400 | `INVALID_SLUG` | Slug doesn't match validation rules |
| Weak password | 400 | `WEAK_PASSWORD` | Password doesn't meet complexity requirements |
| Rate limit exceeded | 429 | `RATE_LIMITED` | Too many requests; includes `Retry-After` header |
| Inactive user login | 401 | `ACCOUNT_DISABLED` | User account has been deactivated |
| Missing org context in cloud mode | 400 | `ORG_REQUIRED` | X-Organization-Id header or org_id claim missing |
| Duplicate team name in org | 409 | `DUPLICATE_NAME` | Team name already exists in this organization |
| Duplicate workspace name in team | 409 | `DUPLICATE_NAME` | Workspace name already exists in this team |

All error responses follow a consistent JSON structure:
```json
{
  "error": {
    "code": "ERROR_CODE",
    "message": "Human-readable description"
  }
}
```

## Testing Strategy

### Property-Based Tests (using FsCheck for .NET)

Each correctness property maps to a property-based test with minimum 100 iterations. The PBT library for this C#/.NET project is **FsCheck** (with xUnit integration via `FsCheck.Xunit`).

- **Property 1**: Generate random valid org creation inputs → verify atomicity and JWT claims
  - Tag: `Feature: organization-iam, Property 1: Organization creation atomicity`
- **Property 2**: Generate random strings → verify SlugValidator matches specification
  - Tag: `Feature: organization-iam, Property 2: Slug validation`
- **Property 3**: Generate random strings → verify PasswordValidator matches specification
  - Tag: `Feature: organization-iam, Property 3: Password validation`
- **Property 4**: Generate random team/workspace creation sequences → verify OrganizationId inheritance
  - Tag: `Feature: organization-iam, Property 4: Hierarchy org inheritance`
- **Property 5**: Generate users with random refresh token counts → deactivate → verify all revoked
  - Tag: `Feature: organization-iam, Property 5: User deactivation revokes all refresh tokens`
- **Property 6**: Generate team memberships with workspace access → remove from team → verify access revoked
  - Tag: `Feature: organization-iam, Property 6: Team removal revokes workspace access`
- **Property 7**: Generate random user/role/action combinations → verify PermissionService grants/denies correctly
  - Tag: `Feature: organization-iam, Property 7: Role-based permission boundaries`
- **Property 8**: Generate random TeamWorkspaceAccess flag combinations → verify CanAsync matches flags
  - Tag: `Feature: organization-iam, Property 8: Granular permission flag evaluation`
- **Property 9**: Generate N TeamWorkspaceAccess records for same workspace → verify merged = OR of all
  - Tag: `Feature: organization-iam, Property 9: Multi-team permission merge is union`
- **Property 10**: Generate resources in two orgs → query from each → verify isolation
  - Tag: `Feature: organization-iam, Property 10: Organization data isolation`
- **Property 11**: Generate random user/org data → create JWT → decode and verify claims + expiry
  - Tag: `Feature: organization-iam, Property 11: JWT claims and expiry correctness`
- **Property 12**: Generate refresh tokens → submit for rotation → verify old revoked, new issued
  - Tag: `Feature: organization-iam, Property 12: Refresh token rotation`
- **Property 13**: Generate random passwords → hash → verify same password matches, different doesn't
  - Tag: `Feature: organization-iam, Property 13: Bcrypt password hashing round-trip`
- **Property 14**: Generate random auth events → verify audit entries created with correct fields
  - Tag: `Feature: organization-iam, Property 14: Auth audit logging completeness`
- **Property 15**: Generate random request counts per IP → verify first 10 allowed, rest rejected
  - Tag: `Feature: organization-iam, Property 15: Rate limiter correctness`
- **Property 16**: Generate users with zero team memberships → verify no workspace access
  - Tag: `Feature: organization-iam, Property 16: Zero-team user has no workspace access`

### Unit Tests (Example-Based)

- Landing page renders login and create org buttons
- Login form displays email/password fields
- Org creation form displays all required fields
- Unauthenticated redirect to landing page
- Duplicate slug error message
- Duplicate email error message
- Expired refresh token returns 401
- Inactive user login rejected
- Local mode bypasses auth
- Cloud mode requires JWT
- Multi-org user sees org selector
- Single-org user auto-selects
- Logout clears all storage

### Integration Tests

- Full org creation → login → token refresh → API call flow
- Permission enforcement on each existing controller (WorkspacesController, RunsController, WorkspaceVariablesController, VcsController, StateController, DriftController)
- Deployment mode switching (local ↔ cloud)
- Rate limiting end-to-end with Redis
- Audit log persistence after auth events
