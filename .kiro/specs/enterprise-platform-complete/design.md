# Design Document: Enterprise Platform Complete

## Overview

This design extends the existing Terraform Validation Platform into a comprehensive enterprise infrastructure management suite by adding seven new capabilities. The platform currently uses a .NET/C# backend with clean architecture (Domain → Application → Infrastructure → Api layers), a React/TypeScript frontend with Vite, PostgreSQL for persistence, Redis for caching, and Docker for deployment.

The design preserves the existing architectural patterns — repository interfaces in Domain, configuration classes in Application, service implementations in Infrastructure, and REST controllers in Api — while adding new modules for each capability. Cross-cutting concerns (authentication, audit, caching) reuse existing infrastructure where possible.

### Key Design Decisions

1. **Tauri for Desktop**: Chosen over Electron for smaller binary size, lower memory usage, and Rust-based security. The existing React frontend is packaged unchanged inside a Tauri webview.
2. **Strategy Pattern for AI Providers**: The existing `AiService` single-provider approach is replaced with an `IModelProvider` strategy pattern, allowing hot-swapping between Claude, GPT, DeepSeek, and Gemini.
3. **Environment as First-Class Entity**: Rather than a string field on `WorkspaceEntity`, environments become a typed enum with associated behaviors (lock timeouts, approval policies, cleanup rules).
4. **Module Registry with S3 Backend**: Module archives stored in S3 (consistent with existing `ArtifactStorageConfig`), metadata in PostgreSQL, with the Terraform module protocol for source resolution.
5. **AWS Pricing API with Redis Cache**: Cost estimation uses the AWS Pricing API with a 24-hour Redis cache (leveraging existing Redis infrastructure) for performance.
6. **SSO via ITfoxtec.Identity.Saml2 and Microsoft.AspNetCore.Authentication.OpenIdConnect**: Battle-tested .NET libraries for SAML 2.0 and OIDC respectively.
7. **Audit Export as Background Service**: Follows the existing `DriftDetectionBackgroundService` pattern — a hosted service that batches and exports events asynchronously.

## Architecture

```mermaid
graph TB
    subgraph "Client Layer"
        WEB[React Web App]
        DESKTOP[Tauri Desktop App]
    end

    subgraph "API Layer"
        API[.NET API Controllers]
        SSE[SSE Event Stream]
    end

    subgraph "Service Layer"
        AI[AI Chat Service]
        SSO[SSO Service]
        PROMO[Promotion Pipeline Service]
        COST[Cost Estimator Service]
        REG[Module Registry Service]
        AUDIT_EXP[Audit Log Exporter]
        ENV[Environment Service]
    end

    subgraph "Infrastructure"
        PG[(PostgreSQL)]
        REDIS[(Redis Cache)]
        S3[(S3 / Artifact Storage)]
        IDP[Identity Provider<br/>SAML/OIDC]
        AWS_PRICING[AWS Pricing API]
    end

    subgraph "Export Destinations"
        S3_EXPORT[(S3 Bucket)]
        CW[(CloudWatch Logs)]
        SIEM[SIEM Webhook]
    end

    DESKTOP -->|Tauri Webview| WEB
    WEB --> API
    DESKTOP -->|Native APIs| API

    API --> AI
    API --> SSO
    API --> PROMO
    API --> COST
    API --> REG
    API --> AUDIT_EXP
    API --> ENV

    AI --> REDIS
    AI -->|Provider APIs| IDP
    SSO --> IDP
    PROMO --> PG
    COST --> AWS_PRICING
    COST --> REDIS
    REG --> S3
    REG --> PG
    AUDIT_EXP --> S3_EXPORT
    AUDIT_EXP --> CW
    AUDIT_EXP --> SIEM
    ENV --> PG
```

### Desktop Application Architecture

```mermaid
graph LR
    subgraph "Tauri Shell (Rust)"
        TRAY[System Tray]
        UPDATER[Auto-Updater]
        CRED[Credential Store]
        OFFLINE[Offline Queue<br/>SQLite]
        FS[File System Access]
    end

    subgraph "Webview (React)"
        APP[Existing Frontend]
        BRIDGE[Tauri JS Bridge]
    end

    APP --> BRIDGE
    BRIDGE --> TRAY
    BRIDGE --> UPDATER
    BRIDGE --> CRED
    BRIDGE --> OFFLINE
    BRIDGE --> FS
```

## Components and Interfaces

### 1. Desktop Application (Tauri)

**New Project**: `packages/desktop/` (Tauri + Rust backend)

| Component | Responsibility |
|-----------|---------------|
| `src-tauri/main.rs` | Tauri app entry, window management |
| `src-tauri/tray.rs` | System tray icon and menu |
| `src-tauri/updater.rs` | Auto-update check, download, verify |
| `src-tauri/credentials.rs` | OS keychain integration |
| `src-tauri/offline_queue.rs` | SQLite-backed offline operation queue |
| `src-tauri/filesystem.rs` | Native file/directory picking, .tf scanning |
| `src/bridge/` (TS) | Tauri invoke wrappers for the React frontend |

**Key Interfaces**:
```typescript
// Frontend bridge (TypeScript)
interface TauriBridge {
  storeCredential(key: string, value: string): Promise<void>;
  getCredential(key: string): Promise<string | null>;
  getConnectivityStatus(): Promise<boolean>;
  enqueueOfflineOperation(op: OfflineOperation): Promise<void>;
  getQueuedOperations(): Promise<OfflineOperation[]>;
  cancelQueuedOperation(id: string): Promise<void>;
  openDirectoryPicker(): Promise<string | null>;
  scanTerraformProject(path: string): Promise<FileTreeNode[]>;
  readFile(path: string): Promise<string>;
}
```

### 2. Environment & Promotion Pipeline

**New Services in Infrastructure**:

| Component | Responsibility |
|-----------|---------------|
| `EnvironmentService` | Environment tier management, sandbox rules |
| `PromotionPipelineService` | Promotion workflow orchestration |
| `ApprovalGateService` | Approval collection and validation |
| `EnvironmentCleanupBackgroundService` | Auto-cleanup of idle dev workspaces |

**Key Interface**:
```csharp
public interface IPromotionPipelineService
{
    Task<Promotion> InitiatePromotionAsync(Guid sourceRunId, string targetEnvironment, CancellationToken ct);
    Task<Promotion> ApproveAsync(Guid promotionId, Guid approverId, CancellationToken ct);
    Task<Promotion> RejectAsync(Guid promotionId, Guid rejecterId, string reason, CancellationToken ct);
    Task<List<Promotion>> GetPromotionChainAsync(Guid runId, CancellationToken ct);
}

public interface IEnvironmentService
{
    Task<TimeSpan> GetLockTimeoutAsync(string environmentTier, CancellationToken ct);
    Task<int> GetRequiredApproversAsync(Guid orgId, string environmentTier, CancellationToken ct);
    Task<bool> RequiresApprovalAsync(string environmentTier, CancellationToken ct);
}
```

### 3. Multi-Model AI Chat

**Refactored Service with Provider Strategy**:

| Component | Responsibility |
|-----------|---------------|
| `IModelProvider` | Abstract interface for all AI providers |
| `ClaudeModelProvider` | Anthropic Claude implementation |
| `OpenAiModelProvider` | OpenAI GPT implementation |
| `DeepSeekModelProvider` | DeepSeek implementation |
| `GeminiModelProvider` | Google Gemini implementation |
| `AiChatService` (refactored) | Routing, key resolution, conversation management |
| `AiKeyVault` | Encrypted key storage and resolution (org vs user) |

**Key Interface**:
```csharp
public interface IModelProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    Task<ChatResponse> SendAsync(ChatRequest request, string apiKey, CancellationToken ct);
    Task<bool> ValidateKeyAsync(string apiKey, CancellationToken ct);
    int MaxOutputTokens { get; }
}

public interface IAiChatService
{
    Task<ChatResponse> ChatAsync(Guid userId, Guid workspaceId, string message, string? providerId, CancellationToken ct);
    Task<List<ModelProviderInfo>> GetAvailableModelsAsync(Guid userId, Guid orgId, CancellationToken ct);
    Task SetPreferenceAsync(Guid userId, Guid? workspaceId, string providerId, CancellationToken ct);
}
```

### 4. Private Module Registry

**New Services**:

| Component | Responsibility |
|-----------|---------------|
| `ModuleRegistryService` | Module CRUD, version management |
| `ModuleStorageService` | S3 archive upload/download |
| `ModuleMetadataExtractor` | Parse .tf files to extract variables, outputs, providers |
| `ModuleRegistryController` | REST API endpoints |

**Key Interface**:
```csharp
public interface IModuleRegistryService
{
    Task<Module> CreateModuleAsync(CreateModuleRequest request, CancellationToken ct);
    Task<ModuleVersion> PublishVersionAsync(Guid moduleId, string version, Stream archive, CancellationToken ct);
    Task<Stream> DownloadVersionAsync(Guid moduleId, string version, CancellationToken ct);
    Task<PagedResult<Module>> SearchAsync(ModuleSearchQuery query, CancellationToken ct);
    Task<ModuleDetail> GetDetailAsync(Guid moduleId, CancellationToken ct);
    Task DeleteVersionAsync(Guid moduleId, string version, CancellationToken ct);
}
```

### 5. Enhanced Cost Estimation

**Refactored/New Services**:

| Component | Responsibility |
|-----------|---------------|
| `CostEstimatorService` (enhanced) | Orchestrate pricing lookups, produce cost breakdowns |
| `AwsPricingApiClient` | Query AWS Pricing API |
| `PricingCacheService` | Redis-backed pricing cache (24h TTL) |

**Key Interface**:
```csharp
public interface ICostEstimatorService
{
    Task<CostBreakdown> EstimateAsync(PlanOutput planOutput, CancellationToken ct);
    Task<CostHistory> GetHistoryAsync(Guid workspaceId, int recentRuns, CancellationToken ct);
    Task RefreshPricingCacheAsync(CancellationToken ct);
    Task<PricingCacheStatus> GetCacheStatusAsync(CancellationToken ct);
}

public interface IAwsPricingApiClient
{
    Task<ResourcePricing?> GetPricingAsync(string resourceType, string region, CancellationToken ct);
}
```

### 6. SSO/SAML Authentication

**New Services**:

| Component | Responsibility |
|-----------|---------------|
| `SsoService` | SSO flow orchestration, user provisioning |
| `SamlHandler` | SAML 2.0 assertion processing and validation |
| `OidcHandler` | OIDC token exchange and validation |
| `GroupMappingService` | IDP group to platform team synchronization |
| `SsoConfigurationService` | SSO provider configuration management |

**Key Interface**:
```csharp
public interface ISsoService
{
    Task<string> InitiateSamlLoginAsync(Guid orgId, CancellationToken ct);
    Task<AuthResult> ProcessSamlCallbackAsync(string samlResponse, CancellationToken ct);
    Task<string> InitiateOidcLoginAsync(Guid orgId, CancellationToken ct);
    Task<AuthResult> ProcessOidcCallbackAsync(string code, string state, CancellationToken ct);
    Task<bool> ValidateSsoConfigAsync(SsoConfiguration config, CancellationToken ct);
}

public interface IGroupMappingService
{
    Task SynchronizeGroupsAsync(Guid userId, Guid orgId, List<string> idpGroups, CancellationToken ct);
    Task<List<GroupMapping>> GetMappingsAsync(Guid orgId, CancellationToken ct);
}
```

### 7. Audit Log Export

**New Services**:

| Component | Responsibility |
|-----------|---------------|
| `AuditLogExporterService` | Batch queuing and dispatch |
| `AuditExportBackgroundService` | Background hosted service for batch delivery |
| `S3ExportDestination` | S3 delivery implementation |
| `CloudWatchExportDestination` | CloudWatch Logs delivery |
| `SiemExportDestination` | SIEM webhook delivery |
| `ExportDeadLetterQueue` | Failed batch storage |

**Key Interface**:
```csharp
public interface IAuditLogExporter
{
    Task QueueForExportAsync(AuditEntry entry, CancellationToken ct);
    Task<List<ExportDestination>> GetDestinationsAsync(Guid orgId, CancellationToken ct);
    Task<ExportDestination> ConfigureDestinationAsync(ExportDestinationConfig config, CancellationToken ct);
    Task<bool> TestConnectivityAsync(ExportDestinationConfig config, CancellationToken ct);
    Task DeleteDestinationAsync(Guid destinationId, CancellationToken ct);
}

public interface IExportDestination
{
    string DestinationType { get; }
    Task<bool> TestConnectivityAsync(CancellationToken ct);
    Task DeliverBatchAsync(IReadOnlyList<AuditEntry> entries, CancellationToken ct);
}
```

## Data Models

### New Entities

```csharp
// Environment & Promotion
public enum EnvironmentTier { Development, Staging, Production }

public class EnvironmentConfig
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public int DevAutoCleanupDays { get; set; } = 30;
    public int StagingRequiredApprovers { get; set; } = 1;
    public int ProductionRequiredApprovers { get; set; } = 2;
}

public class Promotion
{
    public Guid Id { get; set; }
    public Guid SourceRunId { get; set; }
    public Guid? TargetRunId { get; set; }
    public Guid SourceWorkspaceId { get; set; }
    public Guid TargetWorkspaceId { get; set; }
    public string SourceEnvironment { get; set; } = null!;
    public string TargetEnvironment { get; set; } = null!;
    public string Status { get; set; } = "pending"; // pending, approved, rejected, applied
    public Guid InitiatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<PromotionApproval> Approvals { get; set; } = new();
}

public class PromotionApproval
{
    public Guid Id { get; set; }
    public Guid PromotionId { get; set; }
    public Guid ReviewerId { get; set; }
    public string Decision { get; set; } = null!; // approved, rejected
    public string? Reason { get; set; }
    public DateTime Timestamp { get; set; }
}

// Environment Variable Override
public class EnvironmentVariableOverride
{
    public Guid Id { get; set; }
    public Guid WorkspaceVariableId { get; set; }
    public string EnvironmentTier { get; set; } = null!;
    public string Value { get; set; } = null!;
    public bool IsSensitive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

// AI Chat
public class AiApiKey
{
    public Guid Id { get; set; }
    public Guid? OrganizationId { get; set; } // null = user-level
    public Guid? UserId { get; set; }         // null = org-level
    public string ProviderId { get; set; } = null!;
    public string EncryptedKey { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class AiModelPreference
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? WorkspaceId { get; set; } // null = user-level default
    public string ProviderId { get; set; } = null!;
}

public class AiConversationMessage
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Role { get; set; } = null!; // user, assistant
    public string Content { get; set; } = null!;
    public string ProviderId { get; set; } = null!;
    public DateTime Timestamp { get; set; }
}

// Module Registry
public class RegistryModule
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = null!;
    public string Namespace { get; set; } = null!;
    public string Provider { get; set; } = null!;
    public string? Description { get; set; }
    public string? SourceUrl { get; set; }
    public int DownloadCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<RegistryModuleVersion> Versions { get; set; } = new();
}

public class RegistryModuleVersion
{
    public Guid Id { get; set; }
    public Guid ModuleId { get; set; }
    public string Version { get; set; } = null!; // semver
    public string ArchivePath { get; set; } = null!; // S3 key
    public long ArchiveSize { get; set; }
    public string? Changelog { get; set; }
    public string? Readme { get; set; }
    public int DownloadCount { get; set; }
    public ModuleMetadata Metadata { get; set; } = new();
    public DateTime PublishedAt { get; set; }
}

public class ModuleMetadata
{
    public List<ModuleVariable> InputVariables { get; set; } = new();
    public List<ModuleOutput> Outputs { get; set; } = new();
    public List<string> RequiredProviders { get; set; } = new();
    public List<string> ResourceTypes { get; set; } = new();
}

// Cost Estimation
public class CostEstimate
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public decimal TotalMonthlyCost { get; set; }
    public decimal? PreviousMonthlyCost { get; set; }
    public decimal? DeltaMonthlyCost { get; set; }
    public string Status { get; set; } = "available"; // available, unavailable
    public string? UnavailableReason { get; set; }
    public List<ResourceCostItem> Resources { get; set; } = new();
    public DateTime CreatedAt { get; set; }
}

public class ResourceCostItem
{
    public string Address { get; set; } = null!;
    public string ResourceType { get; set; } = null!;
    public decimal MonthlyCost { get; set; }
    public decimal? PreviousCost { get; set; }
    public string DeltaType { get; set; } = null!; // create, destroy, modify, no-change
}

// SSO
public class SsoConfiguration
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Protocol { get; set; } = null!; // saml, oidc
    public bool Enabled { get; set; }
    public bool AutoProvisioningEnabled { get; set; } = true;
    public string DefaultRole { get; set; } = "member";
    // SAML fields
    public string? SamlEntityId { get; set; }
    public string? SamlSsoUrl { get; set; }
    public string? SamlCertificate { get; set; }
    public string? SamlEmailAttribute { get; set; }
    public string? SamlFirstNameAttribute { get; set; }
    public string? SamlLastNameAttribute { get; set; }
    public string? SamlGroupsAttribute { get; set; }
    // OIDC fields
    public string? OidcClientId { get; set; }
    public string? OidcClientSecret { get; set; }
    public string? OidcIssuerUrl { get; set; }
    public string? OidcScopes { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class GroupMapping
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string IdpGroupName { get; set; } = null!;
    public Guid TeamId { get; set; }
    public DateTime CreatedAt { get; set; }
}

// Audit Export
public class ExportDestination
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string DestinationType { get; set; } = null!; // s3, cloudwatch, siem
    public string Name { get; set; } = null!;
    // S3 config
    public string? S3BucketName { get; set; }
    public string? S3Prefix { get; set; }
    public string? S3Region { get; set; }
    public string? S3RoleArn { get; set; }
    // CloudWatch config
    public string? CwLogGroupName { get; set; }
    public string? CwRegion { get; set; }
    public string? CwRoleArn { get; set; }
    // SIEM config
    public string? SiemWebhookUrl { get; set; }
    public string? SiemAuthHeader { get; set; }
    public string? SiemPayloadFormat { get; set; } // json, cef
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}

public class RetentionPolicy
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public int RetentionDays { get; set; } = 90; // 30, 60, 90, 180, 365, -1 (indefinite)
    public DateTime UpdatedAt { get; set; }
}

public class AuditExportBatch
{
    public Guid Id { get; set; }
    public Guid DestinationId { get; set; }
    public string Status { get; set; } = "pending"; // pending, delivered, failed
    public int EventCount { get; set; }
    public int RetryCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public string? ErrorMessage { get; set; }
}
```

### Database Schema Changes (PostgreSQL)

New tables: `environment_configs`, `promotions`, `promotion_approvals`, `environment_variable_overrides`, `ai_api_keys`, `ai_model_preferences`, `ai_conversation_messages`, `registry_modules`, `registry_module_versions`, `cost_estimates`, `resource_cost_items`, `sso_configurations`, `group_mappings`, `export_destinations`, `retention_policies`, `audit_export_batches`.

Modified tables:
- `workspaces`: Add `environment_tier` column (varchar, default 'development')
- `audit_entries`: Add `organization_id`, `ip_address`, `resource_type`, `resource_id`, `actor_email` columns


## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system—essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Offline Queue FIFO Replay Ordering

*For any* sequence of operations enqueued while offline, when connectivity is restored the replay order SHALL match the original insertion order (FIFO), and after each successful replay the queue size decreases by exactly one while failed operations remain in the queue without blocking subsequent operations.

**Validates: Requirements 4.2, 4.3, 4.4**

### Property 2: Environment Variable Override Merge Precedence

*For any* workspace variable with environment-tier overrides, the Variable_Merger SHALL return the tier-specific override value when one exists for the current workspace environment, and fall back to the base variable value when no override exists. Additionally, if the base variable has a sensitive flag, the override value SHALL be masked in all API responses.

**Validates: Requirements 9.2, 9.6**

### Property 3: AI Model Preference Resolution Chain

*For any* user making an AI chat request, the system SHALL resolve the model provider by checking (in order): workspace-level preference, user-level preference, org-level default. The resolved provider SHALL only be usable if a valid API key exists (personal key taking priority over org key), and providers without any configured key SHALL be excluded from the available models list.

**Validates: Requirements 10.3, 10.4, 10.5, 11.5, 11.7**

### Property 4: Semantic Version Validation

*For any* version string submitted to the Module Registry, it SHALL be accepted if and only if it conforms to semantic versioning format (MAJOR.MINOR.PATCH where each component is a non-negative integer). Any non-conforming string SHALL be rejected with a validation error.

**Validates: Requirements 13.3**

### Property 5: Module Version Uniqueness

*For any* module in the registry, publishing a version with a version string that already exists for that module SHALL return a conflict error, and the existing version SHALL remain unchanged.

**Validates: Requirements 13.5**

### Property 6: Module Search Relevance

*For any* text search query against the module registry, all returned results SHALL match the query term in at least one of: module name, namespace, provider, or description. No module that does not match on any of these fields SHALL appear in results.

**Validates: Requirements 14.2**

### Property 7: Cost Breakdown Arithmetic Consistency

*For any* plan output with resource costs, the total monthly cost SHALL equal the sum of all individual per-resource monthly costs, the delta SHALL equal total minus previous total, and each per-resource delta SHALL equal its new cost minus its previous cost. All values SHALL be represented in USD with exactly two decimal precision.

**Validates: Requirements 16.2, 16.4, 16.7**

### Property 8: Cost Breakdown Resource Grouping

*For any* cost breakdown, resources SHALL be grouped by resource type such that every resource in a group shares the same resource type, and no resource appears in more than one group.

**Validates: Requirements 16.3**

### Property 9: SAML Assertion Validation

*For any* SAML assertion, the SSO_Service SHALL accept it if and only if: (a) the XML signature is valid against the configured IDP certificate, (b) the audience restriction matches the platform entity ID, and (c) the current time falls within NotBefore minus 5 minutes and NotOnOrAfter plus 5 minutes (clock skew tolerance).

**Validates: Requirements 18.4, 18.5, 18.6**

### Property 10: OIDC Token Validation

*For any* OIDC token, the SSO_Service SHALL accept it if and only if: (a) the JWT signature is valid against the provider's JWKS keys, (b) the issuer matches the configured issuer URL, (c) the audience contains the configured client ID, and (d) the token has not expired.

**Validates: Requirements 19.4, 19.5**

### Property 11: SSO Auto-Provisioning Correctness

*For any* first-time SSO authentication where no matching platform account exists: if auto-provisioning is enabled, a new user SHALL be created with email, first name, and last name from the assertion, assigned to the SSO provider's organization with a default role of "member", using email as the unique identifier. If auto-provisioning is disabled, authentication SHALL be rejected.

**Validates: Requirements 20.1, 20.2, 20.4, 20.5, 20.6**

### Property 12: Group Membership Synchronization

*For any* SSO authentication where the assertion contains group claims, the user's platform team memberships SHALL be updated to exactly match the configured group-to-team mappings: added to teams whose mapped IDP groups appear in the assertion, and removed from teams whose mapped IDP groups no longer appear. All membership changes SHALL be recorded in the audit log.

**Validates: Requirements 21.2, 21.3, 21.7**

### Property 13: Promotion Approval Gate

*For any* promotion targeting a staging or production workspace, it SHALL require approval from at least the configured minimum number of reviewers before transitioning to apply. If any reviewer rejects, the promotion status SHALL become "rejected". The promotion SHALL always record the source and target run IDs for traceability.

**Validates: Requirements 8.3, 8.5, 8.6, 8.7**

### Property 14: Audit Export Batch Size Invariant

*For any* audit export batch, it SHALL contain at most 100 events. Each event in the batch SHALL include all required fields: unique event ID, timestamp, actor user ID, actor email, action type, resource type, resource ID, organization ID, and IP address.

**Validates: Requirements 23.2, 23.8**

### Property 15: Audit Export S3 Path Format

*For any* audit export batch delivered to S3, the object key SHALL follow the pattern `{prefix}/{year}/{month}/{day}/{hour}/{batch-id}.json` where year/month/day/hour are derived from the batch creation timestamp.

**Validates: Requirements 23.3**

### Property 16: Audit Retention Deletion Correctness

*For any* audit log entry, it SHALL be automatically deleted from the platform database when its age exceeds the configured retention period in days. Entries within the retention period SHALL remain untouched. Deletion SHALL not affect data already exported to external destinations.

**Validates: Requirements 24.3, 24.6**

### Property 17: Exponential Backoff Retry Calculation

*For any* failed export delivery attempt (up to 5 retries), the delay before retry N SHALL be 2^(N-1) seconds (1s, 2s, 4s, 8s, 16s). After all 5 retries are exhausted, the batch SHALL be moved to the dead-letter queue.

**Validates: Requirements 23.6, 23.7**

### Property 18: Environment Tier Lock Timeout Enforcement

*For any* workspace, the maximum lock timeout SHALL be determined by its environment tier: 10 minutes for development, 60 minutes for staging, 60 minutes for production. Development workspace locks that exceed the timeout SHALL be automatically released.

**Validates: Requirements 7.1, 7.2**

### Property 19: Development Workspace Auto-Approve

*For any* run in a workspace with environment tier "development", the plan-to-apply transition SHALL NOT require approval (auto-approve enabled by default).

**Validates: Requirements 7.6**

### Property 20: Module Archive Size Limit

*For any* module version upload, if the archive size exceeds 50 MB, the upload SHALL be rejected with an error. Archives of 50 MB or less SHALL be accepted (assuming other validations pass).

**Validates: Requirements 13.7**

### Property 21: Conversation Context Preservation

*For any* AI chat session within a workspace, all previous messages SHALL be included as context when sending a new message to the model provider. When the user switches model provider mid-conversation, the full conversation history SHALL be carried forward to the new provider.

**Validates: Requirements 12.4, 12.5**

### Property 22: Module Source Reference Format

*For any* module in the registry, the generated source reference snippet SHALL follow the format `source = "app.example.com/{org}/{module}/{provider}"` where org, module, and provider correspond to the module's actual namespace, name, and provider fields.

**Validates: Requirements 14.4**

## Error Handling

### Desktop Application

| Scenario | Handling |
|----------|----------|
| Network connectivity lost | Display status indicator, queue write operations, continue read from cache |
| Offline queue operation fails on replay | Mark as failed with details, notify user, continue processing remaining |
| Auto-update download fails | Retry 3× with exponential backoff, show error after exhaustion |
| Invalid update signature | Reject update, log security event, notify user |
| Terraform CLI not found locally | Display error with installation instructions |
| OS credential store unavailable | Fall back to encrypted file storage with user warning |

### Environment & Promotion Pipeline

| Scenario | Handling |
|----------|----------|
| Promotion target workspace not configured | Return 400 with descriptive message |
| User lacks reviewer permission | Return 403 |
| Source run not in "applied" state | Return 400 — only applied runs can be promoted |
| All reviewers reject | Mark promotion "rejected", notify initiator with reasons |
| Lock timeout exceeded (dev) | Auto-release lock, log event, notify lock holder |
| Concurrent promotion attempt | Return 409 conflict if promotion already pending for target |

### Multi-Model AI Chat

| Scenario | Handling |
|----------|----------|
| Provider API key invalid | Validate on save, return error with specific message |
| Provider rate-limited | Return 429 to user, suggest switching provider |
| Provider service unavailable | Return 503 with suggestion to try alternative provider |
| Token limit exceeded | Truncate context from oldest messages, retry |
| No API key configured for selected provider | Return 400 with explanation |

### Module Registry

| Scenario | Handling |
|----------|----------|
| Invalid module archive (no .tf file) | Return 400 with validation details |
| Duplicate version string | Return 409 conflict |
| Archive exceeds 50 MB | Return 413 with size limit information |
| S3 upload failure | Retry 3×, return 500 on exhaustion |
| Non-admin attempts version deletion | Return 403 |
| Module not found | Return 404 |

### Cost Estimation

| Scenario | Handling |
|----------|----------|
| AWS Pricing API unavailable | Use cached data if available, else mark "unavailable" |
| Unknown resource type in plan | Skip resource, include in breakdown with "pricing unavailable" note |
| Redis cache miss | Query AWS API, cache result, return estimate |
| Pricing data stale (>24h) | Return cached data but flag staleness in response |

### SSO/SAML Authentication

| Scenario | Handling |
|----------|----------|
| Invalid SAML signature | Reject auth, log failure with details, return error to user |
| SAML assertion expired | Reject auth, suggest user retry login |
| OIDC token validation failure | Reject auth, display error message |
| Auto-provisioning disabled + unknown user | Reject auth, display "contact administrator" message |
| IDP unreachable during config test | Return validation error with connectivity details |

### Audit Log Export

| Scenario | Handling |
|----------|----------|
| Export destination unreachable | Retry 5× with exponential backoff (1s, 2s, 4s, 8s, 16s) |
| All retries exhausted | Move to dead-letter queue, notify org admins |
| Destination config validation fails | Reject save, display specific error |
| Batch too large for destination | Split batch and retry |

## Testing Strategy

### Dual Testing Approach

This feature uses both property-based tests and example-based unit/integration tests for comprehensive coverage.

**Property-Based Testing Library**: [FsCheck](https://fscheck.github.io/FsCheck/) for .NET (C#) — well-established PBT library for the .NET ecosystem with xUnit integration.

**Configuration**:
- Minimum 100 iterations per property test
- Each property test tagged with: `Feature: enterprise-platform-complete, Property {N}: {title}`
- Properties run as part of the standard `dotnet test` suite

### Property Tests (Universal Properties)

| Property | Component Under Test | Generator Strategy |
|----------|---------------------|-------------------|
| P1: FIFO Replay | `OfflineQueueService` | Random sequences of operations with random success/failure outcomes |
| P2: Variable Merge | `VariableMerger` (enhanced) | Random variables with random tier overrides, random workspace environments |
| P3: Preference Resolution | `AiChatService` | Random combinations of workspace/user/org preferences and key configurations |
| P4: Semver Validation | `ModuleRegistryService` | Random strings including valid semver, near-misses, and garbage |
| P5: Version Uniqueness | `ModuleRegistryService` | Random module + version pairs with intentional duplicates |
| P6: Module Search | `ModuleRegistryService` | Random module catalogs with random search queries |
| P7: Cost Arithmetic | `CostEstimatorService` | Random plan outputs with random resource counts and costs |
| P8: Cost Grouping | `CostEstimatorService` | Random resource lists with various resource types |
| P9: SAML Validation | `SamlHandler` | Random assertions with valid/invalid signatures, timestamps, audiences |
| P10: OIDC Validation | `OidcHandler` | Random JWTs with valid/invalid claims |
| P11: Auto-Provisioning | `SsoService` | Random SSO assertions with random org configs (enabled/disabled) |
| P12: Group Sync | `GroupMappingService` | Random group lists with random mapping configurations |
| P13: Approval Gate | `PromotionPipelineService` | Random promotion requests with random approval/rejection sequences |
| P14: Batch Size | `AuditExportBackgroundService` | Random event streams of various sizes |
| P15: S3 Path Format | `S3ExportDestination` | Random timestamps and batch IDs |
| P16: Retention Deletion | `RetentionCleanupService` | Random audit entries with random ages and retention configs |
| P17: Exponential Backoff | `AuditExportBackgroundService` | Random retry counts |
| P18: Lock Timeout | `EnvironmentService` | Random workspaces with random environment tiers |
| P19: Dev Auto-Approve | `PromotionPipelineService` | Random development workspace runs |
| P20: Archive Size Limit | `ModuleRegistryService` | Random archive sizes around the 50MB boundary |
| P21: Context Preservation | `AiChatService` | Random conversation sequences with random provider switches |
| P22: Source Reference Format | `ModuleRegistryService` | Random module metadata (org, name, provider) |

### Unit Tests (Example-Based)

- Desktop: Notification routing by event type, credential store/retrieve, UI state transitions
- Environment: Tier assignment, color badge mapping, default behavior
- Promotion: API endpoint responses (400/403/409), promotion chain display
- AI Chat: Markdown rendering output, error message formatting, streaming SSE format
- Module Registry: API endpoint CRUD responses, authorization checks (401/403)
- Cost Estimation: UI panel display logic, unavailable state handling
- SSO: Configuration save/load, attribute mapping, login button visibility
- Audit: CSV export format, pagination, filter combinations

### Integration Tests

- Desktop ↔ API: Online/offline transitions, queue sync behavior
- Promotion Pipeline: Full dev→staging→production flow with real DB
- AI Chat: Provider API calls with test keys (mocked providers)
- Module Registry: Upload→publish→download→resolve flow with S3 mock
- Cost Estimation: Plan→estimate flow with mocked AWS Pricing API
- SSO: Full SAML/OIDC authentication flow with test IDP
- Audit Export: Event→queue→batch→deliver flow with mocked destinations

### Test Project Structure

```
tests/
├── TerraformValidation.Tests.Unit/
│   ├── Desktop/
│   ├── Environments/
│   ├── AiChat/
│   ├── ModuleRegistry/
│   ├── CostEstimation/
│   ├── Sso/
│   └── AuditExport/
├── TerraformValidation.Tests.Property/
│   ├── OfflineQueueProperties.cs
│   ├── VariableMergerProperties.cs
│   ├── AiPreferenceResolutionProperties.cs
│   ├── SemverValidationProperties.cs
│   ├── ModuleVersionProperties.cs
│   ├── ModuleSearchProperties.cs
│   ├── CostBreakdownProperties.cs
│   ├── SamlValidationProperties.cs
│   ├── OidcValidationProperties.cs
│   ├── AutoProvisioningProperties.cs
│   ├── GroupSyncProperties.cs
│   ├── PromotionApprovalProperties.cs
│   ├── AuditBatchProperties.cs
│   ├── RetentionDeletionProperties.cs
│   ├── LockTimeoutProperties.cs
│   └── ConversationContextProperties.cs
└── TerraformValidation.Tests.Integration/
    ├── PromotionPipelineTests.cs
    ├── ModuleRegistryFlowTests.cs
    ├── SsoFlowTests.cs
    ├── AuditExportFlowTests.cs
    └── CostEstimationFlowTests.cs
```
