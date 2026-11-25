# Implementation Plan: Enterprise Platform Complete

## Overview

This implementation plan covers seven major capabilities for the Terraform Validation Platform: Desktop Application (Tauri), Dev/Test Environment Workflow, Multi-Model AI Chat, Private Module Registry, Enhanced Cost Estimation, SSO/SAML Authentication, and Audit Log Export. Tasks are organized to build foundational components first, then layer features incrementally with cross-cutting integration at the end.

## Tasksgo ahe

- [x] 1. Set up project structure, shared domain models, and database migrations
  - [x] 1.1 Create domain entities and enums for all new features
    - Add `EnvironmentTier` enum, `Promotion`, `PromotionApproval`, `EnvironmentConfig`, `EnvironmentVariableOverride` entities to Domain layer
    - Add `AiApiKey`, `AiModelPreference`, `AiConversationMessage` entities
    - Add `RegistryModule`, `RegistryModuleVersion`, `ModuleMetadata` entities
    - Add `CostEstimate`, `ResourceCostItem` entities
    - Add `SsoConfiguration`, `GroupMapping` entities
    - Add `ExportDestination`, `RetentionPolicy`, `AuditExportBatch` entities
    - _Requirements: 6.1, 8.1, 9.1, 10.1, 13.1, 16.1, 18.1, 22.1, 24.1_

  - [x] 1.2 Create repository interfaces in Domain layer
    - Define `IPromotionRepository`, `IEnvironmentConfigRepository`
    - Define `IAiApiKeyRepository`, `IAiModelPreferenceRepository`, `IAiConversationRepository`
    - Define `IModuleRegistryRepository`, `IModuleVersionRepository`
    - Define `ICostEstimateRepository`
    - Define `ISsoConfigurationRepository`, `IGroupMappingRepository`
    - Define `IExportDestinationRepository`, `IRetentionPolicyRepository`, `IAuditExportBatchRepository`
    - _Requirements: 8.1, 10.1, 13.1, 16.1, 18.1, 22.1, 24.1_

  - [x] 1.3 Create service interfaces in Application layer
    - Define `IPromotionPipelineService`, `IEnvironmentService`, `IApprovalGateService`
    - Define `IModelProvider`, `IAiChatService`, `IAiKeyVault`
    - Define `IModuleRegistryService`, `IModuleStorageService`, `IModuleMetadataExtractor`
    - Define `ICostEstimatorService`, `IAwsPricingApiClient`, `IPricingCacheService`
    - Define `ISsoService`, `ISamlHandler`, `IOidcHandler`, `IGroupMappingService`
    - Define `IAuditLogExporter`, `IExportDestination`
    - _Requirements: 8.1, 10.1, 13.1, 16.1, 18.1, 22.1_

  - [x] 1.4 Create EF Core database migrations for all new tables
    - Add migration for `environment_configs`, `promotions`, `promotion_approvals`
    - Add migration for `environment_variable_overrides`
    - Add migration for `ai_api_keys`, `ai_model_preferences`, `ai_conversation_messages`
    - Add migration for `registry_modules`, `registry_module_versions`
    - Add migration for `cost_estimates`, `resource_cost_items`
    - Add migration for `sso_configurations`, `group_mappings`
    - Add migration for `export_destinations`, `retention_policies`, `audit_export_batches`
    - Add `environment_tier` column to `workspaces` table
    - Add `organization_id`, `ip_address`, `resource_type`, `resource_id`, `actor_email` columns to `audit_entries`
    - _Requirements: 6.1, 6.2, 9.1, 11.1, 13.1, 16.1, 18.1, 22.1, 24.1_

  - [x] 1.5 Implement EF Core repository implementations in Infrastructure layer
    - Implement all repository interfaces with PostgreSQL persistence
    - Configure entity type configurations for new entities
    - _Requirements: 8.1, 13.1, 16.1, 18.1, 22.1, 24.1_

- [x] 2. Implement Environment & Promotion Pipeline services
  - [x] 2.1 Implement EnvironmentService with tier management and sandbox rules
    - Implement `GetLockTimeoutAsync` returning 10 min for dev, 60 min for staging/production
    - Implement `GetRequiredApproversAsync` with configurable approver counts
    - Implement `RequiresApprovalAsync` returning false for development tier
    - Implement auto-release of expired dev workspace locks
    - _Requirements: 6.1, 6.4, 7.1, 7.2, 7.6_

  - [x]* 2.2 Write property test for environment tier lock timeout (Property 18)
    - **Property 18: Environment Tier Lock Timeout Enforcement**
    - Verify lock timeout is 10 min for dev, 60 min for staging/production for any workspace
    - **Validates: Requirements 7.1, 7.2**

  - [x]* 2.3 Write property test for development auto-approve (Property 19)
    - **Property 19: Development Workspace Auto-Approve**
    - Verify dev workspace runs never require approval
    - **Validates: Requirements 7.6**

  - [x] 2.4 Implement PromotionPipelineService with approval gates
    - Implement `InitiatePromotionAsync` creating runs in target environment
    - Implement `ApproveAsync` and `RejectAsync` with reviewer validation
    - Implement auto-transition to apply when all approvals collected
    - Record full promotion chain (dev → staging → production)
    - _Requirements: 8.1, 8.2, 8.3, 8.5, 8.6, 8.7_

  - [x]* 2.5 Write property test for promotion approval gate (Property 13)
    - **Property 13: Promotion Approval Gate**
    - Verify staging/production promotions require minimum configured approvers, rejection marks status "rejected", and traceability is maintained
    - **Validates: Requirements 8.3, 8.5, 8.6, 8.7**

  - [x] 2.6 Implement EnvironmentCleanupBackgroundService
    - Implement background service following existing `DriftDetectionBackgroundService` pattern
    - Archive dev workspaces with no runs for configurable period (default 30 days)
    - Send notification 7 days before archival
    - Allow admin to configure cleanup period (7, 14, 30, 60, 90 days)
    - _Requirements: 7.3, 7.4, 7.5_

  - [x] 2.7 Implement EnvironmentVariableOverride merge logic
    - Enhance existing VariableMerger to apply tier-specific overrides
    - Fall back to base value when no override exists for current tier
    - Mask sensitive override values in API responses
    - _Requirements: 9.1, 9.2, 9.6_

  - [x]* 2.8 Write property test for variable override merge precedence (Property 2)
    - **Property 2: Environment Variable Override Merge Precedence**
    - Verify tier-specific override takes priority over base value, and sensitive values are masked
    - **Validates: Requirements 9.2, 9.6**

- [x] 3. Checkpoint - Environment & Promotion
  - Ensure all tests pass, ask the user if questions arise.

- [x] 4. Implement Multi-Model AI Chat services
  - [x] 4.1 Implement IModelProvider strategy pattern with all providers
    - Implement `ClaudeModelProvider` with Anthropic API integration
    - Implement `OpenAiModelProvider` with OpenAI API integration
    - Implement `DeepSeekModelProvider` with DeepSeek API integration
    - Implement `GeminiModelProvider` with Google Gemini API integration
    - Each provider implements `SendAsync`, `ValidateKeyAsync`, and `MaxOutputTokens`
    - _Requirements: 10.1, 10.2, 12.4_

  - [x] 4.2 Implement AiKeyVault for encrypted key storage and resolution
    - Store API keys encrypted at rest using platform secret management
    - Resolve keys with personal key priority over org-level key
    - Validate keys via minimal test request on save
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5, 11.6_

  - [x] 4.3 Implement AiChatService with routing and conversation management
    - Implement model preference resolution chain (workspace → user → org default)
    - Route requests to selected provider using resolved API key
    - Maintain conversation context per workspace session
    - Carry forward conversation history on provider switch
    - Enforce configurable max token limit (default 4096)
    - Exclude providers without configured keys from available list
    - _Requirements: 10.2, 10.3, 10.4, 10.5, 11.5, 11.7, 12.4, 12.5, 12.7_

  - [x]* 4.4 Write property test for AI model preference resolution (Property 3)
    - **Property 3: AI Model Preference Resolution Chain**
    - Verify resolution order: workspace preference → user preference → org default, with key availability checks
    - **Validates: Requirements 10.3, 10.4, 10.5, 11.5, 11.7**

  - [x]* 4.5 Write property test for conversation context preservation (Property 21)
    - **Property 21: Conversation Context Preservation**
    - Verify all previous messages included as context, and history carries forward on provider switch
    - **Validates: Requirements 12.4, 12.5**

- [x] 5. Implement Private Module Registry services
  - [x] 5.1 Implement ModuleRegistryService with CRUD and version management
    - Create module with org scoping (id, organizationId, name, namespace, provider, description)
    - Publish versions with semantic version validation
    - Enforce version uniqueness per module (409 on duplicate)
    - Enforce 50 MB archive size limit
    - Track download counts per version
    - _Requirements: 13.1, 13.3, 13.5, 13.7, 14.7_

  - [x]* 5.2 Write property test for semantic version validation (Property 4)
    - **Property 4: Semantic Version Validation**
    - Verify only MAJOR.MINOR.PATCH format with non-negative integers is accepted
    - **Validates: Requirements 13.3**

  - [x]* 5.3 Write property test for module version uniqueness (Property 5)
    - **Property 5: Module Version Uniqueness**
    - Verify duplicate version string returns conflict, existing version unchanged
    - **Validates: Requirements 13.5**

  - [x]* 5.4 Write property test for module archive size limit (Property 20)
    - **Property 20: Module Archive Size Limit**
    - Verify archives over 50 MB are rejected, archives at or below 50 MB are accepted
    - **Validates: Requirements 13.7**

  - [x] 5.5 Implement ModuleStorageService with S3 backend
    - Upload module archives to S3 with organization-scoped path isolation
    - Download module archives by module ID and version
    - _Requirements: 13.4, 14.5_

  - [x] 5.6 Implement ModuleMetadataExtractor
    - Parse .tf files from archive to extract input variables, outputs, required providers, resource types
    - Validate archive contains valid root module (at minimum a main.tf or .tf file)
    - Extract README if present
    - _Requirements: 13.2, 13.6, 14.3_

  - [x] 5.7 Implement module search and discovery logic
    - Text search across module name, namespace, provider, and description
    - Generate source reference snippet in format `source = "app.example.com/{org}/{module}/{provider}"`
    - Paginated search results with download counts
    - _Requirements: 14.1, 14.2, 14.4, 14.6_

  - [x]* 5.8 Write property test for module search relevance (Property 6)
    - **Property 6: Module Search Relevance**
    - Verify all results match query term in at least one searchable field, no non-matching results returned
    - **Validates: Requirements 14.2**

  - [x]* 5.9 Write property test for module source reference format (Property 22)
    - **Property 22: Module Source Reference Format**
    - Verify generated snippet matches `source = "app.example.com/{org}/{module}/{provider}"` format
    - **Validates: Requirements 14.4**

- [x] 6. Checkpoint - AI Chat & Module Registry
  - Ensure all tests pass, ask the user if questions arise.

- [x] 7. Implement Enhanced Cost Estimation services
  - [x] 7.1 Implement AwsPricingApiClient
    - Query AWS Pricing API for resource pricing by type and region
    - Handle API unavailability gracefully
    - _Requirements: 16.1, 16.6_

  - [x] 7.2 Implement PricingCacheService with Redis backend
    - Cache pricing data with 24-hour TTL using existing Redis infrastructure
    - Return cached data when AWS API unavailable
    - Support cache refresh on demand
    - _Requirements: 16.5, 16.6_

  - [x] 7.3 Implement CostEstimatorService orchestration
    - Produce CostBreakdown with per-resource monthly cost, total, and delta
    - Group resources by resource type
    - Calculate deltas per changed resource (cost before vs. after)
    - Display all values in USD with two decimal precision
    - Mark estimate "unavailable" when pricing data missing without blocking run
    - _Requirements: 16.1, 16.2, 16.3, 16.4, 16.5, 16.6, 16.7_

  - [x]* 7.4 Write property test for cost breakdown arithmetic consistency (Property 7)
    - **Property 7: Cost Breakdown Arithmetic Consistency**
    - Verify total equals sum of per-resource costs, delta equals total minus previous, USD two decimal precision
    - **Validates: Requirements 16.2, 16.4, 16.7**

  - [x]* 7.5 Write property test for cost breakdown resource grouping (Property 8)
    - **Property 8: Cost Breakdown Resource Grouping**
    - Verify resources grouped by type, no resource in multiple groups, all resources in exactly one group
    - **Validates: Requirements 16.3**

- [x] 8. Implement SSO/SAML Authentication services
  - [x] 8.1 Implement SamlHandler for SAML 2.0 assertion processing
    - Validate SAML assertion XML signature against configured IDP certificate
    - Validate audience restriction matches platform entity ID
    - Validate timestamp conditions (NotBefore/NotOnOrAfter) with 5-minute clock skew tolerance
    - Extract user attributes (email, first name, last name, groups) from assertion
    - Use ITfoxtec.Identity.Saml2 library
    - _Requirements: 18.3, 18.4, 18.5, 18.6, 18.7, 18.8_

  - [x]* 8.2 Write property test for SAML assertion validation (Property 9)
    - **Property 9: SAML Assertion Validation**
    - Verify assertion accepted only when signature valid AND audience matches AND timestamp within tolerance
    - **Validates: Requirements 18.4, 18.5, 18.6**

  - [x] 8.3 Implement OidcHandler for OIDC token exchange and validation
    - Validate JWT signature using provider's JWKS endpoint
    - Validate issuer, audience, and expiration claims
    - Support standard OIDC scopes: openid, profile, email, groups
    - Use Microsoft.AspNetCore.Authentication.OpenIdConnect
    - _Requirements: 19.3, 19.4, 19.5, 19.6, 19.7_

  - [x]* 8.4 Write property test for OIDC token validation (Property 10)
    - **Property 10: OIDC Token Validation**
    - Verify token accepted only when signature valid AND issuer matches AND audience matches AND not expired
    - **Validates: Requirements 19.4, 19.5**

  - [x] 8.5 Implement SsoService with login flows and auto-provisioning
    - Implement `InitiateSamlLoginAsync` and `ProcessSamlCallbackAsync`
    - Implement `InitiateOidcLoginAsync` and `ProcessOidcCallbackAsync`
    - Auto-provision users on first SSO login (create account with email, name from assertion)
    - Assign auto-provisioned users to org with default "member" role
    - Reject auth when auto-provisioning disabled and user unknown
    - Use email as unique identifier for account matching
    - _Requirements: 18.2, 19.2, 20.1, 20.2, 20.3, 20.4, 20.5, 20.6_

  - [x]* 8.6 Write property test for SSO auto-provisioning (Property 11)
    - **Property 11: SSO Auto-Provisioning Correctness**
    - Verify new user created with correct attributes when enabled, auth rejected when disabled
    - **Validates: Requirements 20.1, 20.2, 20.4, 20.5, 20.6**

  - [x] 8.7 Implement GroupMappingService for IDP group-to-team synchronization
    - Add user to teams whose mapped IDP groups appear in assertion
    - Remove user from teams whose mapped IDP groups no longer appear
    - Support one-to-one and many-to-one group-to-team mappings
    - Re-evaluate membership on each login
    - Log all membership changes for audit
    - _Requirements: 21.1, 21.2, 21.3, 21.4, 21.5, 21.6, 21.7_

  - [x]* 8.8 Write property test for group membership synchronization (Property 12)
    - **Property 12: Group Membership Synchronization**
    - Verify team memberships exactly match configured mappings from assertion groups, changes logged
    - **Validates: Requirements 21.2, 21.3, 21.7**

  - [x] 8.9 Implement SsoConfigurationService
    - Save/load SAML config (entity ID, SSO URL, certificate, attribute mappings)
    - Save/load OIDC config (client ID, client secret, issuer URL, scope)
    - Validate configuration by test connection to IDP
    - _Requirements: 18.1, 18.8, 19.1, 29.2, 29.3_

- [x] 9. Checkpoint - SSO & Cost Estimation
  - Ensure all tests pass, ask the user if questions arise.

- [x] 10. Implement Audit Log Export services
  - [x] 10.1 Implement AuditLogExporterService with batch queuing
    - Queue audit events for export to all configured destinations
    - Batch events: up to 100 per batch or every 60 seconds
    - Include all required fields: event ID, timestamp, actor (user ID, email), action type, resource type, resource ID, org ID, IP address
    - _Requirements: 23.1, 23.2, 23.8_

  - [x]* 10.2 Write property test for audit export batch size invariant (Property 14)
    - **Property 14: Audit Export Batch Size Invariant**
    - Verify batches contain at most 100 events, each event has all required fields
    - **Validates: Requirements 23.2, 23.8**

  - [x] 10.3 Implement S3ExportDestination
    - Write events as newline-delimited JSON files
    - Use path pattern `{prefix}/{year}/{month}/{day}/{hour}/{batch-id}.json`
    - _Requirements: 23.3_

  - [x]* 10.4 Write property test for S3 path format (Property 15)
    - **Property 15: Audit Export S3 Path Format**
    - Verify object key follows `{prefix}/{year}/{month}/{day}/{hour}/{batch-id}.json` pattern
    - **Validates: Requirements 23.3**

  - [x] 10.5 Implement CloudWatchExportDestination
    - Write events as structured JSON log entries to configured log group
    - _Requirements: 23.4_

  - [x] 10.6 Implement SiemExportDestination
    - POST events as JSON arrays with content-type headers
    - Support JSON and CEF payload formats
    - _Requirements: 23.5_

  - [x] 10.7 Implement AuditExportBackgroundService with retry logic
    - Follow existing `DriftDetectionBackgroundService` pattern
    - Retry failed deliveries up to 5 times with exponential backoff (1s, 2s, 4s, 8s, 16s)
    - Move to dead-letter queue after all retries exhausted
    - Notify org admins on permanent failure
    - _Requirements: 23.6, 23.7_

  - [x]* 10.8 Write property test for exponential backoff retry (Property 17)
    - **Property 17: Exponential Backoff Retry Calculation**
    - Verify delay for retry N is 2^(N-1) seconds, batch moves to DLQ after 5 retries
    - **Validates: Requirements 23.6, 23.7**

  - [x] 10.9 Implement RetentionCleanupService
    - Automatically delete audit entries exceeding configured retention period
    - Support configurable periods: 30, 60, 90, 180, 365 days, or indefinite
    - Default to 90 days for new organizations
    - Do not affect data already exported to external destinations
    - _Requirements: 24.1, 24.2, 24.3, 24.4, 24.6_

  - [x]* 10.10 Write property test for audit retention deletion (Property 16)
    - **Property 16: Audit Retention Deletion Correctness**
    - Verify entries deleted when age exceeds retention period, entries within period remain, exported data unaffected
    - **Validates: Requirements 24.3, 24.6**

  - [x] 10.11 Implement Export destination configuration and connectivity validation
    - Configure S3 (bucket, prefix, region, role ARN), CloudWatch (log group, region, role ARN), SIEM (URL, auth header, format)
    - Test connectivity on save, reject config if validation fails
    - _Requirements: 22.1, 22.2, 22.3, 22.4, 22.5, 22.6, 22.7_

- [x] 11. Checkpoint - Audit Log Export
  - Ensure all tests pass, ask the user if questions arise.

- [x] 12. Implement API controllers for all new features
  - [x] 12.1 Implement PromotionController (Promotion Pipeline API)
    - `POST /api/v1/workspaces/{id}/promote` — initiate promotion
    - `GET /api/v1/promotions/{id}` — get promotion status
    - `POST /api/v1/promotions/{id}/approve` — record approval
    - `POST /api/v1/promotions/{id}/reject` — record rejection with reason
    - `GET /api/v1/workspaces/{id}/promotions` — workspace promotion history
    - Handle 400 (no target workspace), 403 (no reviewer permission)
    - _Requirements: 27.1, 27.2, 27.3, 27.4, 27.5, 27.6, 27.7_

  - [x] 12.2 Implement EnvironmentController and workspace environment endpoints
    - Add environment tier selector to workspace create/edit endpoints
    - Expose environment tier as filterable field on workspace list
    - Require confirmation when downgrading from production
    - Environment variable override CRUD endpoints nested under workspace variables
    - _Requirements: 6.2, 6.5, 6.6, 9.3, 9.4, 9.5_

  - [x] 12.3 Implement AiChatController (AI Chat API)
    - `POST /api/v1/ai/chat` — send message with model selection
    - `GET /api/v1/ai/models` — available providers with status
    - `PUT /api/v1/ai/preferences` — save model preference
    - `GET /api/v1/ai/conversations/{workspaceId}` — conversation history
    - `DELETE /api/v1/ai/conversations/{workspaceId}` — clear history
    - Stream responses via SSE when Accept header includes "text/event-stream"
    - Return 400 when provider has no configured key
    - _Requirements: 28.1, 28.2, 28.3, 28.4, 28.5, 28.6, 28.7_

  - [x] 12.4 Implement ModuleRegistryController (Module Registry API)
    - `GET /api/v1/registry/modules` — list with pagination and search
    - `POST /api/v1/registry/modules` — create module
    - `POST /api/v1/registry/modules/{id}/versions` — publish version (tar.gz upload)
    - `GET /api/v1/registry/modules/{id}/versions/{version}/download` — download archive
    - `GET /api/v1/registry/modules/{id}` — module detail with versions
    - `DELETE /api/v1/registry/modules/{id}/versions/{version}` — admin-only delete
    - Return 401 for unauthenticated, 403 for non-admin delete attempts
    - _Requirements: 15.1, 15.2, 15.3, 15.4, 15.5, 15.6, 15.7, 15.8_

  - [x] 12.5 Implement SsoController (SSO Authentication API)
    - `GET /api/v1/sso/configuration` — get SSO config (secrets redacted)
    - `PUT /api/v1/sso/configuration` — create/update SSO config
    - `POST /api/v1/sso/test` — validate SSO config with test connection
    - `GET /api/v1/sso/group-mappings` — list group mappings
    - `POST /api/v1/sso/group-mappings` — create mapping
    - `DELETE /api/v1/sso/group-mappings/{id}` — delete mapping
    - `POST /api/v1/auth/saml/callback` — process SAML assertion
    - `GET /api/v1/auth/oidc/callback` — process OIDC callback
    - Return 403 for non-admin SSO config modifications
    - _Requirements: 29.1, 29.2, 29.3, 29.4, 29.5, 29.6, 29.7, 29.8, 29.9_

  - [x] 12.6 Implement AuditLogController (Audit Log API)
    - `GET /api/v1/audit-logs` — paginated list with filters (actor, action, resource type, date range)
    - `GET /api/v1/audit-logs/{id}` — single entry with full payload
    - `GET /api/v1/audit-logs/export` — CSV export with filters
    - `GET /api/v1/audit-export/destinations` — list export destinations
    - `POST /api/v1/audit-export/destinations` — create destination
    - `DELETE /api/v1/audit-export/destinations/{id}` — remove destination
    - Return 401 for unauthenticated, 403 for non-admin
    - _Requirements: 26.1, 26.2, 26.3, 26.4, 26.5, 26.6, 26.7, 26.8_

  - [x] 12.7 Implement CostEstimationController (Cost Estimation API)
    - `GET /api/v1/runs/{runId}/cost-estimate` — cost breakdown for plan
    - `GET /api/v1/workspaces/{id}/cost-history` — historical cost trends
    - `GET /api/v1/cost/pricing-status` — cache status
    - `POST /api/v1/cost/refresh-pricing` — force cache refresh (admin only)
    - Return 200 with status "unavailable" when pricing missing
    - _Requirements: 30.1, 30.2, 30.3, 30.4, 30.5, 30.6_

- [x] 13. Checkpoint - API Controllers
  - Ensure all tests pass, ask the user if questions arise.

- [x] 14. Implement Frontend components for Environment & Promotion
  - [x] 14.1 Implement workspace environment tier UI
    - Add environment tier selector dropdown to workspace create/edit forms
    - Display color-coded environment badge (blue dev, yellow staging, red production)
    - Add environment tier filter to workspace list page
    - Show confirmation dialog when downgrading from production
    - _Requirements: 6.2, 6.3, 6.5, 6.6_

  - [x] 14.2 Implement promotion pipeline UI
    - Add "Promote to Staging/Production" button on run detail page (after successful apply)
    - Display pending promotion with reviewer status on run detail
    - Show approval/rejection UI for designated reviewers
    - Display promotion chain (dev → staging → production) for traceability
    - _Requirements: 8.1, 8.2, 8.8_

  - [x] 14.3 Implement environment variable override UI
    - Multi-column view showing base value and override values per tier
    - CRUD controls for per-environment overrides
    - Mask sensitive override values
    - _Requirements: 9.1, 9.3, 9.4_

- [x] 15. Implement Frontend components for AI Chat
  - [x] 15.1 Implement Model Selector dropdown in agent panel
    - Display available providers with name, icon, and description
    - Show only providers with valid API keys configured
    - Disable unavailable providers with tooltip explaining missing key
    - Persist selection as workspace-level preference
    - _Requirements: 10.1, 10.3, 10.4, 10.6, 11.7_

  - [x] 15.2 Implement AI Chat markdown rendering
    - Render responses with full markdown (headings, lists, bold, italic, links, tables)
    - Syntax-highlighted fenced code blocks (HCL, JSON, YAML, bash)
    - Inline code with monospace font and distinct background
    - Display error messages with provider switch suggestions
    - _Requirements: 12.1, 12.2, 12.3, 12.6_

  - [x] 15.3 Implement AI key management UI
    - Organization settings "AI Configuration" section for admin key management
    - User profile "Personal AI Keys" section for personal keys
    - Key validation feedback (success/error) on save
    - _Requirements: 11.1, 11.4, 11.6_

- [x] 16. Implement Frontend components for Module Registry, Cost, SSO, and Audit
  - [x] 16.1 Implement Module Registry catalog and detail pages
    - Searchable catalog page with module name, latest version, description, download count
    - Module detail page with versions, variables, outputs, providers, resource types, README
    - Copy-to-clipboard source reference snippet
    - Versions tab with release dates and changelogs
    - _Requirements: 14.1, 14.2, 14.3, 14.4, 14.6_

  - [x] 16.2 Implement Cost Estimation UI panel
    - Cost Estimation panel on run detail page with total monthly cost
    - Delta indicator showing cost change vs. current state
    - Expandable per-resource breakdown with individual costs
    - Green "+" for creates, red "-" for destroys, before/after for modifications
    - Workspace overview showing current total monthly cost
    - "Unavailable" state message when pricing data missing
    - _Requirements: 17.1, 17.2, 17.3, 17.4, 17.5, 17.6, 17.7, 17.8_

  - [x] 16.3 Implement SSO configuration UI
    - SSO Configuration section in org settings (SAML: entity ID, SSO URL, certificate, attribute mappings)
    - OIDC configuration (client ID, client secret, issuer URL, scope)
    - "Sign in with SSO" button on login page
    - Group Mappings management section
    - Auto-provisioning enable/disable toggle
    - _Requirements: 18.1, 18.2, 18.8, 19.1, 19.2, 20.3, 21.1_

  - [x] 16.4 Implement Audit Trail UI
    - Dedicated audit log page in org settings (reverse chronological order)
    - Filter by date range, actor, action type, resource type, resource ID
    - Text search across event descriptions
    - Each entry shows timestamp, actor, action, resource, IP address
    - Click-to-expand detail panel with full payload (before/after values)
    - Pagination (50 per page) with previous/next navigation
    - "Download CSV" action for filtered view
    - Admin-only access
    - _Requirements: 25.1, 25.2, 25.3, 25.4, 25.5, 25.6, 25.7, 25.8_

  - [x] 16.5 Implement Audit Export configuration UI
    - Export destinations management in org settings
    - S3, CloudWatch, SIEM destination configuration forms
    - Connectivity test on save with feedback
    - Retention policy configuration (30/60/90/180/365/indefinite)
    - Confirmation dialog when shortening retention period
    - _Requirements: 22.1, 22.2, 22.3, 22.4, 22.5, 22.6, 22.7, 24.1, 24.2, 24.5_

- [x] 17. Checkpoint - Frontend implementation
  - Ensure all tests pass, ask the user if questions arise.

- [x] 18. Implement Desktop Application (Tauri)
  - [x] 18.1 Set up Tauri project scaffolding
    - Create `packages/desktop/` directory with Tauri configuration
    - Configure Tauri to wrap existing React frontend from `packages/frontend/`
    - Target Windows 10+, macOS 12+, Ubuntu 22.04+
    - Configure API backend URL setting in Tauri config
    - _Requirements: 1.1, 1.2, 1.4, 1.6_

  - [x] 18.2 Implement credential store integration (src-tauri/credentials.rs)
    - Store JWT in OS-native credential store (Windows Credential Manager, macOS Keychain, Linux Secret Service)
    - Implement `storeCredential` and `getCredential` Tauri commands
    - Create TypeScript bridge wrappers in `src/bridge/`
    - _Requirements: 1.3_

  - [x] 18.3 Implement system tray and notifications (src-tauri/tray.rs)
    - Persistent application icon in OS notification area
    - Native notifications for run completions, drift alerts, approval requests
    - Click-to-open action navigating to relevant page
    - Notification preferences panel (enable/disable per category)
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6_

  - [x] 18.4 Implement auto-updater (src-tauri/updater.rs)
    - Check for updates on application start from configured update server
    - Display non-blocking notification with version and changelog
    - Background download with progress display
    - Prompt restart to apply update
    - Retry 3× with exponential backoff on download failure
    - Verify cryptographic signature before applying
    - _Requirements: 3.1, 3.2, 3.3, 3.4, 3.5, 3.6_

  - [x] 18.5 Implement offline queue (src-tauri/offline_queue.rs)
    - SQLite-backed local persistence for write operations while offline
    - Network connectivity detection with status indicator in app header
    - FIFO replay when connectivity restored
    - Success/failure notifications during replay
    - Badge showing pending operation count
    - UI for viewing, reordering, and cancelling queued operations
    - Continue processing remaining operations when one fails
    - _Requirements: 4.1, 4.2, 4.3, 4.4, 4.5, 4.6, 1.5_

  - [x]* 18.6 Write property test for offline queue FIFO replay (Property 1)
    - **Property 1: Offline Queue FIFO Replay Ordering**
    - Verify replay order matches insertion order, queue size decreases by one on success, failed ops don't block subsequent
    - **Validates: Requirements 4.2, 4.3, 4.4**

  - [x] 18.7 Implement native file system access (src-tauri/filesystem.rs)
    - "Open Local Project" with native OS directory picker
    - Scan directory for .tf files and display file tree
    - Read-only syntax-highlighted .tf file viewer
    - "Validate Locally" action using local Terraform CLI
    - Error with installation instructions if CLI not found
    - "Upload to Workspace" action to push files to platform
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.5, 5.6_

- [x] 19. Checkpoint - Desktop Application
  - Ensure all tests pass, ask the user if questions arise.

- [x] 20. Integration wiring and cross-feature connections
  - [x] 20.1 Wire promotion pipeline into run completion flow
    - Trigger "Promote" availability after successful apply in dev workspace
    - Connect approval notifications to system tray (desktop) and SSE (web)
    - Wire environment service into workspace lock management
    - _Requirements: 8.1, 8.8, 2.4_

  - [x] 20.2 Wire cost estimation into plan completion flow
    - Trigger cost estimation automatically when plan completes
    - Integrate cost breakdown display into run detail page
    - Connect workspace cost summary to workspace overview
    - _Requirements: 16.1, 17.1, 17.7_

  - [x] 20.3 Wire SSO into authentication flow
    - Add SSO login button to login page when provider configured
    - Connect auto-provisioning to user creation flow
    - Wire group mapping to team membership on each SSO login
    - _Requirements: 18.2, 19.2, 20.1, 21.2_

  - [x] 20.4 Wire audit log exporter into platform events
    - Connect auditable events (login, run created/applied, variable changed, policy updated, workspace CRUD, team changes) to export queue
    - Integrate retention cleanup as background service
    - _Requirements: 23.1, 24.3_

  - [x] 20.5 Wire module registry into workspace plan resolution
    - Resolve private module source references during plan execution
    - Download specified version from registry during plan
    - _Requirements: 14.5_

  - [x]* 20.6 Write integration tests for cross-feature flows
    - Test promotion pipeline: dev apply → promote → staging approval → apply
    - Test SSO flow: SAML/OIDC login → auto-provision → group sync
    - Test audit export: event → queue → batch → deliver to S3/CloudWatch/SIEM
    - Test module registry: upload → publish → search → download → resolve
    - Test cost estimation: plan → estimate → display
    - _Requirements: 8.1, 18.2, 23.1, 14.5, 16.1_

- [x] 21. Final checkpoint - Ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation between major feature blocks
- Property tests validate universal correctness properties using FsCheck (.NET)
- The design uses C# with .NET backend — all service implementations follow existing clean architecture patterns
- Desktop application (Tauri) uses Rust for native capabilities and TypeScript for bridge wrappers
- Frontend components use existing React/TypeScript with Vite
- All 22 correctness properties from the design document are covered by property test sub-tasks

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1", "1.2", "1.3"] },
    { "id": 1, "tasks": ["1.4"] },
    { "id": 2, "tasks": ["1.5"] },
    { "id": 3, "tasks": ["2.1", "4.1", "5.1", "7.1", "8.1", "10.1"] },
    { "id": 4, "tasks": ["2.2", "2.3", "2.4", "4.2", "5.2", "5.3", "5.4", "5.5", "7.2", "8.2", "8.3", "10.2", "10.3"] },
    { "id": 5, "tasks": ["2.5", "2.6", "2.7", "4.3", "5.6", "5.7", "7.3", "8.4", "8.5", "10.4", "10.5", "10.6"] },
    { "id": 6, "tasks": ["2.8", "4.4", "4.5", "5.8", "5.9", "7.4", "7.5", "8.6", "8.7", "10.7"] },
    { "id": 7, "tasks": ["8.8", "8.9", "10.8", "10.9"] },
    { "id": 8, "tasks": ["10.10", "10.11"] },
    { "id": 9, "tasks": ["12.1", "12.2", "12.3", "12.4", "12.5", "12.6", "12.7"] },
    { "id": 10, "tasks": ["14.1", "14.2", "14.3", "15.1", "15.2", "15.3", "16.1", "16.2", "16.3", "16.4", "16.5"] },
    { "id": 11, "tasks": ["18.1"] },
    { "id": 12, "tasks": ["18.2", "18.3", "18.4"] },
    { "id": 13, "tasks": ["18.5", "18.7"] },
    { "id": 14, "tasks": ["18.6"] },
    { "id": 15, "tasks": ["20.1", "20.2", "20.3", "20.4", "20.5"] },
    { "id": 16, "tasks": ["20.6"] }
  ]
}
```
