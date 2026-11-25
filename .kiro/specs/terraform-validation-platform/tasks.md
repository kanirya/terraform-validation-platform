# Implementation Plan: Terraform Validation & Simulation Platform (.NET 10 Migration)

## Overview

Complete migration from Node.js/TypeScript backend to .NET 10 / ASP.NET Core / C# following Clean Architecture. The React + Vite frontend is retained and updated to match new API endpoints. The implementation follows the design document's layered architecture: Domain → Application → Infrastructure → Api → Workers → AppHost, with EF Core for PostgreSQL, StackExchange.Redis for queue/cache/pub-sub, Docker.DotNet for Runner containers, AWS SDK for .NET for cloud services, and .NET Aspire for local orchestration.

## Tasks

- [x] 1. Remove old Node.js backend and scaffold .NET solution
  - [x] 1.1 Remove old Node.js backend code
    - Delete `packages/backend/` directory (all TypeScript source, dist, configs)
    - Delete `packages/shared/` directory (shared TypeScript types)
    - Delete root `package.json`, `package-lock.json`, `tsconfig.json`, `vitest.config.ts`, `.eslintrc.json`, `.prettierrc`
    - Delete `node_modules/` directory
    - Keep `packages/frontend/` intact
    - _Requirements: 33.1_

  - [x] 1.2 Create .NET solution and project structure
    - Create `TerraformValidation.sln` at repo root
    - Create `src/TerraformValidation.Domain/` class library (.NET 10)
    - Create `src/TerraformValidation.Application/` class library (.NET 10)
    - Create `src/TerraformValidation.Infrastructure/` class library (.NET 10)
    - Create `src/TerraformValidation.Api/` ASP.NET Core Web API project (.NET 10)
    - Create `src/TerraformValidation.Workers/` class library (.NET 10)
    - Create `src/TerraformValidation.AppHost/` .NET Aspire AppHost project
    - Create `tests/TerraformValidation.UnitTests/` xUnit test project
    - Create `tests/TerraformValidation.PropertyTests/` xUnit + FsCheck test project
    - Create `tests/TerraformValidation.IntegrationTests/` xUnit test project
    - Add all projects to the solution file
    - Set up project references: Domain has no dependencies; Application references Domain; Infrastructure references Application; Api references Application and Infrastructure; Workers references Application; AppHost references Api
    - _Requirements: 33.1, 33.5, 34.1, 34.7_


- [x] 2. Implement Domain layer
  - [x] 2.1 Create value objects
    - Implement `EnvironmentName` sealed record with Parse/TryParse and static instances (Dev, Qa, Staging, Prod)
    - Implement `RiskLevel` enum (Low, Medium, High)
    - Implement `ExecutionMode` enum (PlanOnly, LocalApply)
    - Implement `RunStatus` enum (Queued, Running, Success, Failed, TimedOut, Cancelled)
    - Implement `PipelineStage` enum (Queued, StaticAnalysis, Init, Validate, Plan, Analysis, Policy, Cost, Reporting, Complete)
    - Implement `UserRole` enum (Admin, Operator, Viewer)
    - _Requirements: 1.1, 1.4, 2.7, 4.1, 11.4, 19.2, 34.2_

  - [x] 2.2 Create domain entities
    - Implement `Run` entity with all properties (Id, CorrelationId, Environment, Status, CurrentStage, ExecutionMode, TerraformVersion, ProviderVersions, SourceRef, InitiatedBy, timestamps, Error, navigation properties)
    - Implement `PlanArtifact` entity (Id, RunId, StorageBackend, S3Key, S3Bucket, SizeBytes, PlanJson, CreatedAt)
    - Implement `Report` entity (Id, RunId, PlanSummary, RiskClassifications, PolicyViolations, CostEstimation, StaticAnalysis, ExecutionLogs, MarkdownContent)
    - Implement `AuditEntry` entity (Id, Timestamp, UserId, Operation, TargetEnvironment, TargetRunId, Outcome, Details, CorrelationId)
    - Implement `WebhookRegistration` entity (Id, Url, Secret, Events, Environment, ProjectId, Active, timestamps)
    - Implement `DriftReport` entity (Id, Environment, Status, TotalResources, DriftCount, DriftedResources, DetectedAt)
    - Implement supporting records: `SourceReference`, `ExecutionError`, `DriftedResource`, `RiskClassification`, `PlanSummary`, `PolicyViolation`, `CostEstimateData`, `StaticAnalysisData`, `ExecutionLogEntry`
    - _Requirements: 2.4, 5.1, 5.2, 11.5, 13.1, 19.2, 29.1, 31.3, 34.2_

  - [x] 2.3 Create domain exception hierarchy
    - Implement `PlatformException` abstract base class with Code, CorrelationId, Stage, Retryable properties
    - Implement `DomainValidationException`, `NotFoundException`, `ExecutionException`, `InfrastructureException`, `AuthenticationException`, `RateLimitExceededException`, `CredentialException`, `PolicyViolationException`
    - _Requirements: 14.6, 19.2, 34.2_

  - [x] 2.4 Create repository interfaces
    - Define `IRunRepository` (GetById, FindById, List, Add, Update, Search)
    - Define `IAuditRepository` (Add, Query)
    - Define `IWebhookRepository` (Add, FindById, List, Remove)
    - Define `IArtifactRepository` (Add, GetByRunId, DeleteByRunId)
    - Define `IReportRepository` (Add, GetByRunId)
    - Define `IDriftReportRepository` (Add, GetById, ListByEnvironment)
    - All methods accept `CancellationToken`
    - _Requirements: 34.2, 34.7, 41.5_

  - [ ]* 2.5 Write property tests for EnvironmentName value object
    - **Property 2: Invalid environment rejection** — For any string not in {dev, qa, staging, prod}, EnvironmentName.Parse() must throw DomainValidationException
    - **Validates: Requirements 1.4**


- [x] 3. Implement Application layer — service interfaces, DTOs, and configuration
  - [x] 3.1 Create service interfaces
    - Define `IConfigManager` (LoadConfig, ValidateConfig, GetEnvironmentConfig, GetFeatureFlags, ResolveProviderConfig, SerializeConfig, ParseConfig)
    - Define `IExecutionEngine` (ExecuteAsync, CancelExecutionAsync)
    - Define `IDockerManager` (CreateRunnerAsync, ExecuteInRunnerAsync, DestroyRunnerAsync)
    - Define `IPlanAnalyzer` (Analyze, SerializeAnalysis, ParseAnalysis)
    - Define `IPolicyEngine` (EvaluateAsync, LoadPoliciesAsync)
    - Define `IStaticAnalyzer` (AnalyzeAsync)
    - Define `ICostEstimator` (EstimateAsync)
    - Define `IReportGenerator` (Generate, ToMarkdown, ToJson, ParseJson)
    - Define `IQueueManager` (EnqueueAsync, DequeueAsync, GetQueueStatusAsync, AcquireSlotAsync, ReleaseSlotAsync, UpdateConcurrencyLimitsAsync)
    - Define `ICacheManager` (ComputeCacheKey, GetCachedResultAsync, SetCachedResultAsync, InvalidateAsync, InvalidateAllAsync)
    - Define `IWebhookManager` (RegisterAsync, UnregisterAsync, ListWebhooksAsync, DispatchAsync)
    - Define `ICredentialManager` (AssumeRoleAsync, RevokeCredentialsAsync, ValidatePermissionsAsync)
    - Define `IStsService` (AssumeRoleAsync)
    - Define `IArtifactStore` (StorePlanBinaryAsync, StorePlanJsonAsync, GenerateSignedUrlAsync, DeleteArtifactsAsync)
    - Define `IDriftDetector` (DetectDriftAsync)
    - Define `ISearchService` (SearchAsync)
    - Define `IRateLimiter` (CheckLimitAsync, GetRemainingQuotaAsync)
    - Define `IWorkerManager` (RegisterWorkerAsync, DeregisterWorkerAsync, GetWorkerStatusAsync, GetDesiredWorkerCount)
    - Define `IObservabilityService` (EmitMetric, StartSpan, EndSpan)
    - Define `IPipelineOrchestrator` (StartRunAsync, GetRunAsync, ListRunsAsync, CancelRunAsync, ExecutePipelineAsync)
    - Define `IAuditLogger` (LogAsync, QueryAsync)
    - Define `IEventPublisher` (PublishRunStatusAsync, SubscribeAsync returning IAsyncEnumerable)
    - _Requirements: 34.3, 34.7_

  - [x] 3.2 Create DTOs and records
    - Implement `ExecutionRequest`, `ExecutionResult`, `ExecutionStatus` enum, `RetryConfig`
    - Implement `RunnerConfig`, `CommandResult`, `VolumeMount`, `RunnerInstance`
    - Implement `PlanAnalysis`, `PlanSummary`, `ResourceChange`, `DriftIndicator`
    - Implement `PolicyResult`, `PolicyViolation`
    - Implement `StaticAnalysisResult`, `LintResult`, `LintIssue`, `SecurityScanResult`, `SecurityCheck`
    - Implement `CostEstimate`, `ResourceCost`
    - Implement `ReportInput`
    - Implement `RunRequest`, `TemporaryCredentials`, `PermissionCheckResult`
    - Implement `QueuedExecution`, `QueuePosition`, `QueueStatus`, `ConcurrencyLimits`
    - Implement `CachedPlanResult`, `ArtifactReference`
    - Implement `WebhookEvent`, `WebhookPayload`
    - Implement `RateLimitKey`, `RateLimitResult`
    - Implement `WorkerStatus`
    - Implement `RunStatusEvent`
    - Implement `SearchQuery`, `SearchFilters`, `DateRange`, `TextSearch`, `Pagination`, `SortSpec`, `SearchResult<T>`
    - Implement `PlatformMetric`, `TraceSpan`
    - Implement `RunFilters`, `AuditFilters`, `WebhookFilters`
    - _Requirements: 34.3_

  - [x] 3.3 Create configuration classes with IOptions pattern
    - Implement `PlatformConfig` root configuration class
    - Implement `EnvironmentConfig`, `BackendConfig`
    - Implement `FeatureFlagsConfig` (EnableLocalstack, EnableCostAnalysis, EnablePolicyChecks, DarkMode)
    - Implement `ExecutionConfig`, `RetryPolicyConfig`, `ConcurrencyConfig`
    - Implement `AwsAccountConfig`
    - Implement `LocalStackConfig`
    - Implement `CostEstimationConfig`, `SecurityConfig`, `RateLimitingConfig`, `RateLimitWindow`
    - Implement `CachingConfig`, `WebhookRetryConfig`, `WorkerConfig`, `ArtifactStorageConfig`, `ObservabilityConfig`
    - _Requirements: 9.1, 9.3, 9.5, 33.4, 34.3_

  - [x] 3.4 Create Terraform plan JSON model classes
    - Implement `TerraformPlanJson`, `TerraformResourceChange`, `ChangeDetail`, `PlannedValues`, `PriorState`, `TerraformConfiguration`
    - _Requirements: 5.1, 34.3_

  - [x] 3.5 Implement RetryHelper utility
    - Implement `RetryHelper.WithRetryAsync<T>()` with configurable max attempts, exponential backoff, transient error detection
    - Transient errors: `HttpRequestException`, `TimeoutException`, `IOException`, `RedisConnectionException`
    - _Requirements: 19.1, 34.3_


- [x] 4. Checkpoint — Verify solution builds and layer dependencies are correct
  - Ensure `dotnet build` succeeds for the entire solution
  - Verify Domain has no external dependencies, Application references only Domain, Infrastructure references Application
  - Ensure all tests pass, ask the user if questions arise.

- [x] 5. Infrastructure — EF Core persistence layer
  - [x] 5.1 Create PlatformDbContext and entity configurations
    - Implement `PlatformDbContext` with DbSet properties for all entities (Runs, PlanArtifacts, Reports, AuditEntries, Webhooks, DriftReports, CacheEntries, WebhookDeliveries, ExecutionQueue)
    - Implement `RunConfiguration` with Fluent API: table mapping, value object conversions (EnvironmentName, RunStatus, ExecutionMode), JSONB columns (SourceRef, Error, ProviderVersions), indexes (environment, status, created_at DESC, composite search)
    - Implement `PlanArtifactConfiguration` with cascade delete from Run
    - Implement `ReportConfiguration` with JSONB columns (PlanSummary, RiskClassifications, PolicyViolations, CostEstimation, StaticAnalysis, ExecutionLogs)
    - Implement `AuditEntryConfiguration` with indexes on UserId, Timestamp DESC, CorrelationId
    - Implement `WebhookRegistrationConfiguration` with array column for Events
    - Implement `WebhookDeliveryConfiguration` with indexes on status/next_retry_at
    - Implement `DriftReportConfiguration` with JSONB DriftedResources
    - Implement `CacheEntryConfiguration` with unique cache_key index
    - Implement `ExecutionQueueConfiguration`
    - Add NuGet packages: `Microsoft.EntityFrameworkCore`, `Npgsql.EntityFrameworkCore.PostgreSQL`
    - _Requirements: 41.1, 41.2, 41.4, 41.6_

  - [x] 5.2 Create initial EF Core migration
    - Generate initial migration using `dotnet ef migrations add InitialSchema`
    - Verify migration produces the target schema (runs, plan_artifacts, reports, audit_logs, execution_queue, webhooks, webhook_deliveries, cache_entries, drift_reports tables)
    - _Requirements: 41.3_

  - [x] 5.3 Implement repository classes
    - Implement `RunRepository : IRunRepository` with EF Core LINQ queries, filtering, search with pagination
    - Implement `AuditRepository : IAuditRepository` with query filtering by UserId, Operation, DateRange
    - Implement `WebhookRepository : IWebhookRepository` with active/environment filtering
    - Implement `ArtifactRepository : IArtifactRepository`
    - Implement `ReportRepository : IReportRepository`
    - Implement `DriftReportRepository : IDriftReportRepository` with environment filtering
    - _Requirements: 30.3, 41.5_


- [x] 6. Infrastructure — Redis (Queue, Cache, Rate Limiting, Event Publishing)
  - [x] 6.1 Implement QueueManager
    - Implement `QueueManager : IQueueManager` using StackExchange.Redis
    - FIFO queue via Redis list operations (LPUSH to enqueue, RPOP to dequeue)
    - Distributed locking for single-consumer guarantee
    - Concurrency semaphores via Redis atomic counters (INCR/DECR) for global and per-environment limits
    - Worker heartbeats with TTL for stale worker detection
    - Queue status reporting (length, estimated wait, active executions)
    - Add NuGet package: `StackExchange.Redis`
    - _Requirements: 18.1, 18.2, 18.3, 18.4, 18.5, 37.1, 37.2, 37.3, 37.4, 37.5, 37.6_

  - [x] 6.2 Implement CacheManager
    - Implement `CacheManager : ICacheManager` using StackExchange.Redis
    - Cache key computation from (repository, commitSha, environment) tuple
    - Store/retrieve `CachedPlanResult` as JSON in Redis with TTL
    - Invalidate by key or flush all
    - _Requirements: 28.1, 28.2, 28.3, 28.4_

  - [x] 6.3 Implement RateLimiter
    - Implement `RateLimiter : IRateLimiter` using Redis atomic counters with sliding window
    - Per-user and per-IP rate limiting based on `RateLimitingConfig`
    - Return `RateLimitResult` with Allowed, Remaining, ResetAt, RetryAfterMs
    - _Requirements: 26.1, 26.2, 26.3_

  - [x] 6.4 Implement RedisEventPublisher
    - Implement `RedisEventPublisher : IEventPublisher` using Redis pub/sub
    - Publish `RunStatusEvent` to channel keyed by runId
    - Subscribe via `IAsyncEnumerable<RunStatusEvent>` for SSE streaming
    - Handle client disconnections gracefully (unsubscribe from channel)
    - _Requirements: 42.2, 42.3, 42.4, 42.5, 42.6_

  - [ ]* 6.5 Write property tests for Queue and Cache
    - **Property 25: FIFO queue ordering** — For any sequence of enqueued items, dequeue order matches enqueue order
    - **Validates: Requirements 18.4**
    - **Property 41: Cache key determinism and uniqueness** — Same inputs produce same key; different inputs produce different keys
    - **Validates: Requirements 28.1**
    - **Property 42: Cache hit and invalidation round-trip** — Store then lookup returns result; invalidate then lookup returns null
    - **Validates: Requirements 28.2, 28.3**

  - [ ]* 6.6 Write property tests for Rate Limiter
    - **Property 38: Rate limit enforcement** — Requests within MaxRequests/WindowMs are allowed; excess requests are rejected with RetryAfterMs
    - **Validates: Requirements 26.1, 26.2, 26.3**


- [x] 7. Infrastructure — Docker integration (DockerManager)
  - [x] 7.1 Implement DockerManager
    - Implement `DockerManager : IDockerManager` using Docker.DotNet
    - Create Runner containers with configurable image, env vars, volume mounts, network mode, memory/CPU limits
    - Execute commands inside containers via Docker exec API
    - Destroy containers and remove volumes on completion or failure
    - Handle Docker API errors (connection failures, image pull failures, container creation failures) with descriptive messages and retry logic
    - Label containers with `terraform-validation-runner` for reaper identification
    - Add NuGet package: `Docker.DotNet`
    - _Requirements: 2.1, 2.3, 39.1, 39.2, 39.3, 39.4, 39.5_

- [x] 8. Infrastructure — AWS services (STS, S3, DynamoDB, Secrets Manager)
  - [x] 8.1 Implement AwsClientFactory
    - Implement `AwsClientFactory` that creates S3, DynamoDB, STS, and SecretsManager clients
    - Route to LocalStack endpoint when `EnableLocalstack` feature flag is true (ForcePathStyle for S3)
    - Default to standard AWS SDK credential chain when LocalStack is disabled
    - Add NuGet packages: `AWSSDK.SecurityToken`, `AWSSDK.S3`, `AWSSDK.DynamoDBv2`, `AWSSDK.SecretsManager`
    - _Requirements: 40.1, 40.2, 40.3, 40.4, 40.5, 40.6, 46.2, 46.3_

  - [x] 8.2 Implement StsService
    - Implement `StsService : IStsService` using AWS SDK for .NET
    - AssumeRole with configurable RoleArn, SessionName, DurationSeconds
    - Return `TemporaryCredentials` with AccessKeyId, SecretAccessKey, SessionToken, Expiration
    - _Requirements: 24.1, 40.1_

  - [x] 8.3 Implement CredentialManager
    - Implement `CredentialManager : ICredentialManager`
    - Look up RoleArn from EnvironmentConfig for the target environment
    - Call StsService.AssumeRoleAsync with environment-scoped session name
    - Validate permissions via dry-run API calls
    - Revoke credentials (no-op for STS, but clears any cached references)
    - _Requirements: 23.2, 23.4, 24.1, 24.3, 24.4_

  - [x] 8.4 Implement ArtifactStore (S3-backed)
    - Implement `ArtifactStore : IArtifactStore` using AWS SDK S3 client
    - Store plan binary and plan JSON in S3 with run-scoped key paths
    - Route large JSON payloads to S3 based on `JsonSizeThresholdBytes` config
    - Generate pre-signed URLs with configurable TTL
    - Delete artifacts by runId
    - _Requirements: 27.1, 27.2, 27.3, 27.4_

  - [ ]* 8.5 Write property tests for AWS services
    - **Property 33: AWS account isolation per environment** — Distinct environments have different AwsAccountId and RoleArn
    - **Validates: Requirements 23.1, 23.3**
    - **Property 34: STS role assumption correctness** — Correct RoleArn used per environment; returned credentials contain valid fields
    - **Validates: Requirements 23.2, 24.1**
    - **Property 35: Credential injection and scoping** — RunnerConfig env vars match credential values; SessionName includes env and runId
    - **Validates: Requirements 24.2, 24.3**
    - **Property 39: Artifact storage routing by size** — Large payloads go to S3; small payloads may stay in PostgreSQL
    - **Validates: Requirements 27.2, 27.3**
    - **Property 40: Signed URL generation** — URL contains correct bucket/key; expiration matches configured TTL
    - **Validates: Requirements 27.4**


- [x] 9. Infrastructure — CLI execution (ExecutionEngine)
  - [x] 9.1 Implement ExecutionEngine
    - Implement `ExecutionEngine : IExecutionEngine` using System.Diagnostics.Process
    - Execute Terraform CLI commands (init, validate, plan, show -json) sequentially inside Runner containers via DockerManager
    - Capture stdout/stderr asynchronously via Process.BeginOutputReadLine/BeginErrorReadLine
    - Enforce execution timeouts via Process.Kill when timeout exceeded
    - Propagate environment variables (AWS credentials, TF vars) via ProcessStartInfo.EnvironmentVariables
    - Halt on non-zero exit code, capture exit code + stdout + stderr in ExecutionResult
    - Dispose Process resources in finally block
    - Implement retry logic for transient failures during init/plan stages using RetryHelper
    - Block `terraform apply` when ExecutionMode is PlanOnly; log security alert to AuditLog if attempted
    - Support `terraform apply -auto-approve` only when ExecutionMode is LocalApply and EnableLocalstack is true
    - Cleanup: destroy Runner, release concurrency slot, release DynamoDB lock, revoke STS credentials in finally block
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6, 2.7, 3.1, 3.5, 3.6, 4.3, 19.1, 19.3, 19.5, 38.1, 38.2, 38.3, 38.4, 38.5, 38.6_

  - [ ]* 9.2 Write property tests for ExecutionEngine
    - **Property 4: Plan-only mode prevents apply** — PlanOnly mode never constructs apply command; attempted apply produces audit log
    - **Validates: Requirements 2.7, 3.5, 3.6**
    - **Property 5: CLI error pattern detection** — IAM, resource reference, and provider config errors are correctly classified
    - **Validates: Requirements 3.2, 3.3, 3.4**
    - **Property 27: Execution status classification** — Non-zero exit → Failed; timeout → TimedOut; normal completion → Success
    - **Validates: Requirements 2.4, 19.2, 19.3**
    - **Property 28: Retry on transient failures** — Transient failures retry up to MaxAttempts; non-transient failures do not retry
    - **Validates: Requirements 19.1**
    - **Property 29: Cleanup guarantee** — All execution paths release Runner, concurrency slot, locks, and credentials
    - **Validates: Requirements 2.3, 19.5, 24.4**


- [x] 10. Infrastructure — Analysis services (PlanAnalyzer, PolicyEngine, StaticAnalyzer, CostEstimator)
  - [x] 10.1 Implement PlanAnalyzer
    - Implement `PlanAnalyzer : IPlanAnalyzer`
    - Parse Terraform plan JSON, categorize each resource change as create/update/destroy based on Change.Actions
    - Classify risk levels: destroy → High; IAM resources → High; security group/network → Medium; others → Low
    - Generate human-readable diff summary (resource name, change type, risk level)
    - Generate machine-readable JSON output
    - Detect drift indicators (PriorState vs PlannedValues discrepancies)
    - Implement SerializeAnalysis/ParseAnalysis for round-trip
    - _Requirements: 5.1, 5.2, 5.3, 5.4, 5.5, 5.6, 5.7, 5.8_

  - [x] 10.2 Implement PolicyEngine
    - Implement `PolicyEngine : IPolicyEngine`
    - Evaluate plan JSON against OPA rules (invoke OPA CLI or embedded evaluation)
    - Enforce rules: no public S3 buckets, EC2 instance type allowlist, mandatory tags, allowed regions
    - Produce PolicyViolation list with RuleName, Resource, Description, Severity
    - Produce compliance confirmation when all checks pass
    - Load policies from configurable directory
    - _Requirements: 6.1, 6.2, 6.3, 6.4, 6.5, 6.6, 6.7_

  - [x] 10.3 Implement StaticAnalyzer
    - Implement `StaticAnalyzer : IStaticAnalyzer`
    - Run tflint via Process, parse output into LintIssue list (FilePath, Line, Description)
    - Run Checkov via Process, parse output into SecurityCheck list (CheckId, Resource, Description, Severity)
    - Set HasCriticalFindings flag when Checkov reports high/critical severity failures
    - Produce clean scan confirmation when no errors
    - _Requirements: 7.1, 7.2, 7.3, 7.4, 7.5, 7.6_

  - [x] 10.4 Implement CostEstimator
    - Implement `CostEstimator : ICostEstimator`
    - Run Infracost via Process against plan JSON
    - Parse output into per-resource cost breakdown (ResourceName, MonthlyCost, MonthlyDelta)
    - Compute TotalMonthlyDelta; detect cost spike when delta exceeds SpikeThresholdPercent
    - Skip gracefully when enable_cost_analysis is disabled
    - _Requirements: 8.1, 8.2, 8.3, 8.4, 8.5_

  - [ ]* 10.5 Write property tests for PlanAnalyzer
    - **Property 6: Resource change categorization** — Each resource change categorized as exactly one of {create, update, destroy}
    - **Validates: Requirements 5.1**
    - **Property 7: Risk classification by resource type and action** — Destroy → High; IAM → High; security group/network → Medium; others → Low
    - **Validates: Requirements 5.2, 5.3, 5.4**
    - **Property 8: Plan analysis round-trip** — SerializeAnalysis then ParseAnalysis produces equivalent object
    - **Validates: Requirements 5.8**
    - **Property 9: Drift detection** — PriorState/PlannedValues discrepancies flagged as DriftIndicator entries
    - **Validates: Requirements 5.7**

  - [ ]* 10.6 Write property tests for PolicyEngine
    - **Property 10: Policy rule enforcement** — Public S3 → violation; disallowed EC2 type → violation; missing tags → violation; disallowed region → violation; each violation has RuleName, Resource, Description
    - **Validates: Requirements 6.2, 6.3, 6.4, 6.5, 6.6**

  - [ ]* 10.7 Write property tests for StaticAnalyzer and CostEstimator
    - **Property 11: Static analysis output parsing** — tflint errors parsed to LintIssue with FilePath/Line/Description; Checkov failures parsed to SecurityCheck with CheckId/Resource/Description
    - **Validates: Requirements 7.3, 7.4**
    - **Property 12: Critical findings halt pipeline** — HasCriticalFindings true when Checkov has high/critical failures; pipeline does not proceed to plan
    - **Validates: Requirements 7.5**
    - **Property 13: Cost spike detection** — Delta exceeding threshold → CostSpikeDetected true; at or below → false
    - **Validates: Requirements 8.3**
    - **Property 14: Cost estimation output completeness** — Per-resource breakdown present; sum of MonthlyDelta equals TotalMonthlyDelta
    - **Validates: Requirements 8.2, 8.4**


- [x] 11. Infrastructure — ConfigManager, ReportGenerator, and supporting services
  - [x] 11.1 Implement ConfigManager
    - Implement `ConfigManager : IConfigManager`
    - Load YAML and JSON configuration files, validate against schema
    - Resolve environment-specific config (tfvars path, backend config, provider overrides)
    - Resolve provider config: substitute LocalStack endpoint when ExecutionMode is LocalApply and EnableLocalstack is true
    - Isolate provider switching so LocalStack config does not affect real AWS config
    - Reject invalid environment names, missing required fields, wrong types with descriptive errors
    - Implement SerializeConfig/ParseConfig for round-trip (YAML and JSON)
    - Support dynamic environment selection at runtime via API parameters
    - Support dynamic provider configuration overrides per environment
    - _Requirements: 1.1, 1.2, 1.3, 1.4, 1.6, 4.1, 4.2, 4.4, 4.5, 9.1, 9.2, 9.3, 9.4, 9.5, 9.6_

  - [x] 11.2 Implement ReportGenerator
    - Implement `ReportGenerator : IReportGenerator`
    - Aggregate outputs from StaticAnalyzer, PlanAnalyzer, PolicyEngine, CostEstimator into unified Report
    - Include PlanSummary (create/update/destroy counts), RiskClassifications, PolicyViolations, CostEstimation (if enabled), ExecutionLogs with timestamps
    - Generate Markdown and JSON output formats
    - Implement ToJson/ParseJson for round-trip
    - _Requirements: 13.1, 13.2, 13.3, 13.4, 13.5, 13.6, 13.7, 13.8_

  - [x] 11.3 Implement SanitizeHelper utility
    - Implement sensitive data sanitization function
    - Detect and redact AWS access key patterns (AKIA...), secret key patterns, STS session tokens, Terraform state contents
    - Replace matches with `[REDACTED]` marker
    - Ensure zero sensitive pattern matches in output
    - _Requirements: 11.3, 15.4, 22.1, 22.2, 24.5_

  - [x] 11.4 Implement AuditLogger
    - Implement `AuditLogger : IAuditLogger`
    - Record AuditEntry for all operations (successful and denied)
    - Include UserId, Operation, TargetEnvironment, Timestamp, Outcome, CorrelationId
    - Log AWS account context without exposing credentials
    - _Requirements: 11.5, 11.6, 22.4, 23.5, 26.4_

  - [x] 11.5 Implement WebhookManager
    - Implement `WebhookManager : IWebhookManager`
    - Register/unregister webhooks per project or environment
    - Dispatch WebhookEvent on run started/completed/failed with RunId, Environment, Status, Summary
    - Queue failed deliveries for retry with exponential backoff (InitialDelayMs * BackoffMultiplier^(N-1), capped at MaxDelayMs)
    - Stop retrying after MaxAttempts
    - _Requirements: 29.1, 29.2, 29.3, 29.4_

  - [x] 11.6 Implement SearchService
    - Implement `SearchService : ISearchService`
    - Filter runs by environment, status, user, date range
    - Search by run ID, repository, commit SHA using indexed PostgreSQL fields
    - Return paginated SearchResult<Run>
    - _Requirements: 30.1, 30.2, 30.3_

  - [x] 11.7 Implement DriftDetector
    - Implement `DriftDetector : IDriftDetector`
    - Execute `terraform plan -refresh-only` (read-only, no apply/destroy)
    - Compare state against actual infrastructure
    - Generate DriftReport with DriftedResources, DriftCount, Status (clean/drifted)
    - _Requirements: 31.1, 31.2, 31.3, 31.4_

  - [x] 11.8 Implement WorkerManager
    - Implement `WorkerManager : IWorkerManager`
    - Register/deregister workers with heartbeats in Redis
    - Compute desired worker count based on queue length and WorkerConfig (ScaleUpThreshold, ScaleDownThreshold, MinWorkers, MaxWorkers)
    - _Requirements: 25.1, 25.3, 25.4_

  - [ ]* 11.9 Write property tests for ConfigManager
    - **Property 1: Environment backend isolation** — Distinct environments have different S3 key paths and DynamoDB lock table names
    - **Validates: Requirements 1.3, 1.5, 10.5**
    - **Property 3: Config resolution correctness** — Resolved config matches defined values for each environment
    - **Validates: Requirements 1.2, 9.5**
    - **Property 15: Config validation rejects invalid input** — Invalid configs rejected with descriptive error
    - **Validates: Requirements 9.2**
    - **Property 16: Config round-trip** — SerializeConfig then ParseConfig produces equivalent PlatformConfig
    - **Validates: Requirements 9.6**
    - **Property 17: Disabled feature flags cleanly skip capabilities** — Disabled flags skip stage, omit data, no exceptions
    - **Validates: Requirements 4.5, 8.5, 9.4**
    - **Property 30: LocalStack provider isolation** — LocalApply resolves to LocalStack endpoint; does not affect PlanOnly config
    - **Validates: Requirements 4.2, 4.4**

  - [ ]* 11.10 Write property tests for ReportGenerator, Sanitizer, and supporting services
    - **Property 18: Sensitive data sanitization** — All AWS key/secret/token patterns replaced with redaction marker; zero matches remain
    - **Validates: Requirements 11.3, 15.4, 22.1, 22.2, 24.5**
    - **Property 21: Report aggregation completeness** — Report contains PlanSummary with correct counts, RiskClassifications, PolicyViolations, ExecutionLogs; Creates+Updates+Destroys = TotalChanges
    - **Validates: Requirements 13.1, 13.2, 13.3, 13.6, 12.3**
    - **Property 22: Report JSON round-trip** — ToJson then ParseJson produces equivalent Report
    - **Validates: Requirements 13.8**
    - **Property 43: Webhook event dispatch and payload completeness** — Status transitions dispatch correct event type with RunId, Environment, Status, Summary
    - **Validates: Requirements 29.2, 29.3**
    - **Property 44: Webhook retry backoff** — Delay = min(InitialDelayMs * BackoffMultiplier^(N-1), MaxDelayMs); no retries after MaxAttempts
    - **Validates: Requirements 29.4**
    - **Property 46: Drift report correctness** — DriftCount equals DriftedResources length; Status is "drifted" when DriftCount > 0, "clean" when 0
    - **Validates: Requirements 31.3**
    - **Property 47: Drift detection read-only guarantee** — Only read-only commands (plan -refresh-only); no apply/destroy
    - **Validates: Requirements 31.4**
    - **Property 37: Worker scaling logic** — Desired count within [MinWorkers, MaxWorkers]; scales up/down based on thresholds
    - **Validates: Requirements 25.3**


- [x] 12. Infrastructure — Observability (Serilog, Metrics, Tracing)
  - [x] 12.1 Implement ObservabilityService
    - Implement `ObservabilityService : IObservabilityService`
    - Emit custom metrics (execution.duration_ms, execution.queue_latency_ms, worker.utilization_percent, cache.hit_ratio, api.request_latency)
    - Create root TraceSpan and child spans per pipeline stage with shared TraceId and CorrelationId
    - Child spans reference root span's SpanId as ParentSpanId
    - Add NuGet packages: `Serilog.AspNetCore`, `Serilog.Sinks.Console`, `Serilog.Formatting.Compact`, `prometheus-net.AspNetCore`
    - _Requirements: 17.1, 17.2, 17.3, 17.4, 17.5, 32.1, 32.2, 32.3, 32.4, 44.1, 44.3, 44.4, 44.5, 44.6_

  - [ ]* 12.2 Write property tests for Observability
    - **Property 24: Correlation ID propagation** — All log entries, metrics, errors, and audit entries share the same CorrelationId
    - **Validates: Requirements 17.4, 17.5, 19.4**
    - **Property 48: Metrics emission completeness** — Completed execution emits execution.duration_ms, execution.queue_latency_ms, worker.utilization_percent with non-negative values and env/correlationId tags
    - **Validates: Requirements 32.1**
    - **Property 49: Distributed tracing span structure** — Root span + child spans per stage; shared TraceId; child ParentSpanId = root SpanId; all include CorrelationId
    - **Validates: Requirements 32.3**

- [x] 13. Checkpoint — Verify infrastructure layer builds and all interfaces are implemented
  - Ensure `dotnet build` succeeds for the entire solution
  - Verify all Application-layer interfaces have Infrastructure implementations
  - Ensure all tests pass, ask the user if questions arise.


- [x] 14. Implement PipelineOrchestrator (Application layer use case)
  - [x] 14.1 Implement PipelineOrchestrator
    - Implement `PipelineOrchestrator : IPipelineOrchestrator`
    - StartRunAsync: create Run entity, enqueue via QueueManager, return runId
    - ExecutePipelineAsync: assign CorrelationId, run full pipeline sequence:
      1. Static analysis (tflint + Checkov) — halt if critical findings
      2. Check permissions via CredentialManager.ValidatePermissionsAsync — halt if insufficient
      3. Terraform execution (init → validate → plan → show) via ExecutionEngine
      4. Parallel analysis: PlanAnalyzer, PolicyEngine, CostEstimator (if enabled)
      5. Report generation via ReportGenerator
      6. Publish status updates via EventPublisher at each stage
      7. Dispatch webhooks via WebhookManager on completion/failure
    - Handle feature flags: skip cost estimation when disabled, skip policy checks when disabled
    - Set RunStatus.Failed when policy violations or High risk changes detected (CI/CD fail status)
    - Cache results via CacheManager; check cache before execution
    - Update Run entity status at each stage transition
    - _Requirements: 2.2, 5.1, 6.1, 7.1, 7.5, 8.1, 8.5, 9.4, 12.2, 12.3, 12.4, 17.4_

  - [ ]* 14.2 Write property tests for PipelineOrchestrator
    - **Property 23: CI/CD fail status on violations or high risk** — Any PolicyViolation or High RiskLevel → Failed status; zero violations and no High risk → reflects execution outcome
    - **Validates: Requirements 12.4**
    - **Property 36: Permission validation gates execution** — Insufficient permissions → halt before Terraform; sufficient → proceed
    - **Validates: Requirements 23.4**


- [x] 15. Api layer — Controllers, Middleware, and Program.cs
  - [x] 15.1 Implement middleware pipeline
    - Implement `CorrelationIdMiddleware` — extract or generate X-Correlation-ID header, push to Serilog LogContext
    - Implement `ExceptionHandlingMiddleware` — map PlatformException hierarchy to HTTP status codes (400, 401, 403, 404, 429, 500) with consistent JSON error format including correlationId
    - _Requirements: 14.2, 14.3, 14.6, 17.4, 35.2, 35.5_

  - [x] 15.2 Implement API controllers
    - Implement `RunsController` — POST /api/v1/runs (trigger run), GET /api/v1/runs (list with filters), GET /api/v1/runs/{runId} (details), GET /api/v1/runs/{runId}/report, GET /api/v1/runs/{runId}/artifact (signed URL), DELETE /api/v1/runs/{runId} (cancel), GET /api/v1/runs/search
    - Implement `EventsController` — GET /api/v1/events/{runId} (SSE stream via IAsyncEnumerable, text/event-stream content type)
    - Implement `EnvironmentsController` — GET /api/v1/environments
    - Implement `QueueController` — GET /api/v1/queue/status
    - Implement `ConfigController` — PUT /api/v1/config/concurrency
    - Implement `HealthController` — GET /api/v1/health
    - Implement `DriftController` — POST /api/v1/drift-check, GET /api/v1/drift-check/{checkId}
    - Implement `WebhooksController` — POST /api/v1/webhooks, GET /api/v1/webhooks, DELETE /api/v1/webhooks/{webhookId}
    - Implement `CacheController` — DELETE /api/v1/cache, DELETE /api/v1/cache/{cacheKey}
    - Implement `MetricsController` — GET /api/v1/metrics (Prometheus format)
    - Apply [Authorize] policies: ViewerOrAbove for reads, OperatorOrAdmin for writes, AdminOnly for config
    - Use model binding and validation attributes for request deserialization
    - Return HTTP 400 for validation failures with structured error body
    - _Requirements: 12.1, 14.1, 14.2, 14.3, 14.4, 14.5, 14.6, 18.5, 18.6, 31.1, 35.1, 35.3, 35.4_

  - [x] 15.3 Implement Program.cs — DI registration and startup
    - Configure Serilog with JSON formatter, correlation ID enrichment, configurable log levels per namespace
    - Configure JWT Bearer authentication with configurable Authority and Audience
    - Define authorization policies: ViewerOrAbove, OperatorOrAdmin, AdminOnly
    - Register EF Core DbContext with Npgsql provider (scoped lifetime)
    - Register StackExchange.Redis IConnectionMultiplexer (singleton)
    - Register all Application service interfaces → Infrastructure implementations (scoped)
    - Register all repository interfaces → EF Core implementations (scoped)
    - Register BackgroundService workers (QueueConsumerWorker, WebhookDeliveryWorker, ContainerReaperWorker)
    - Bind IOptions configuration sections (PlatformConfig, FeatureFlagsConfig, ExecutionConfig, etc.)
    - Register AWS SDK clients via AwsClientFactory
    - Register Docker.DotNet DockerClient (singleton)
    - Configure middleware pipeline order: CorrelationId → ExceptionHandling → Authentication → Authorization → Controllers → HealthChecks
    - _Requirements: 33.2, 33.3, 33.4, 33.6, 34.4, 34.5, 34.6, 35.6, 36.1, 41.6, 42.1, 43.1, 43.2, 43.3, 43.6, 44.1, 44.2, 44.6_

  - [ ]* 15.4 Write property tests for RBAC and API
    - **Property 19: RBAC authorization decisions** — Viewer can only read; Operator can read + create/delete runs; Admin can do everything
    - **Validates: Requirements 11.4, 14.2, 14.3, 22.3**
    - **Property 20: Audit log completeness** — All operations produce AuditEntry with UserId, Operation, TargetEnvironment, Timestamp, Outcome; denied ops have Outcome="denied"
    - **Validates: Requirements 11.5, 11.6, 22.4, 23.5, 26.4**


- [x] 16. Workers layer — BackgroundService implementations
  - [x] 16.1 Implement QueueConsumerWorker
    - Implement `QueueConsumerWorker : BackgroundService`
    - Poll Redis queue via QueueManager.DequeueAsync with configurable interval
    - Process one job at a time: call PipelineOrchestrator.ExecutePipelineAsync
    - Register worker heartbeat via WorkerManager
    - Handle graceful shutdown via CancellationToken
    - On unhandled exception: log error, mark job as failed, continue polling
    - Use IServiceScopeFactory for scoped service resolution
    - _Requirements: 36.1, 36.2, 36.3, 36.4, 36.5, 36.6_

  - [x] 16.2 Implement WebhookDeliveryWorker
    - Implement `WebhookDeliveryWorker : BackgroundService`
    - Process pending webhook deliveries from Redis queue
    - Retry failed deliveries with exponential backoff per WebhookRetryConfig
    - Handle graceful shutdown
    - _Requirements: 29.4, 36.1_

  - [x] 16.3 Implement ContainerReaperWorker
    - Implement `ContainerReaperWorker : BackgroundService`
    - Periodically scan for orphaned Runner containers (labeled `terraform-validation-runner`, older than 2× timeout)
    - Destroy orphaned containers via DockerManager
    - Run every 60 seconds
    - _Requirements: 19.5, 36.1_

  - [ ]* 16.4 Write property test for concurrency enforcement
    - **Property 26: Concurrency limit enforcement** — Active executions never exceed global limit; per-environment active executions never exceed per-environment limit
    - **Validates: Requirements 18.1, 18.2, 18.3**


- [x] 17. .NET Aspire AppHost and LocalStack seeder
  - [x] 17.1 Implement Aspire AppHost
    - Configure `Program.cs` in AppHost project
    - Add PostgreSQL resource with data volume and PgAdmin
    - Add Redis resource with data volume
    - Add LocalStack container (localstack/localstack:latest) with S3, DynamoDB, STS, SecretsManager services
    - Add API project reference with connections to PostgreSQL, Redis, and LocalStack endpoint
    - Add frontend npm app reference with proxy to API
    - Configure service discovery for automatic endpoint resolution
    - Define health checks for all orchestrated services
    - Support Aspire dashboard for monitoring
    - Add NuGet package: `Aspire.Hosting`, `Aspire.Hosting.PostgreSQL`, `Aspire.Hosting.Redis`
    - _Requirements: 45.1, 45.2, 45.3, 45.4, 45.5, 45.6_

  - [x] 17.2 Implement LocalStackSeeder
    - Implement `LocalStackSeeder : IHostedService` that runs on startup when EnableLocalstack is true
    - Create required S3 buckets (terraform-validation-artifacts, state buckets per environment)
    - Create required DynamoDB tables (lock tables per environment)
    - Create IAM roles for STS assumption
    - Guard with feature flag check and ASPNETCORE_ENVIRONMENT != Production
    - No-op in production
    - _Requirements: 46.1, 46.2, 46.4, 46.5_

- [x] 18. Checkpoint — Verify full backend builds and runs
  - Ensure `dotnet build` succeeds for the entire solution
  - Verify Aspire AppHost starts all services (PostgreSQL, Redis, LocalStack, API)
  - Verify health check endpoint responds
  - Ensure all tests pass, ask the user if questions arise.


- [x] 19. Frontend — Update React + Vite SPA for new .NET API
  - [x] 19.1 Update API client layer
    - Update API base URL and endpoint paths to match new .NET API routes (/api/v1/runs, /api/v1/environments, etc.)
    - Update request/response types to match new .NET DTOs (camelCase JSON from System.Text.Json)
    - Update SSE client to connect to /api/v1/events/{runId}
    - Update authentication to send JWT Bearer tokens
    - Implement sanitize utility to strip sensitive data patterns before rendering
    - _Requirements: 14.1, 15.4, 22.1, 22.2, 42.1_

  - [x] 19.2 Implement Dashboard page
    - Display recent runs list with Run ID, Environment, Status, Timestamp
    - Implement filter bar for Environment and Status filtering
    - Display summary metrics: total runs, failure count, success rate
    - _Requirements: 16.1.1, 16.1.2, 16.1.3_

  - [x] 19.3 Implement Run Details page
    - Display Plan Summary (create/update/destroy counts)
    - Display structured Diff View with expandable resource sections and before/after comparison
    - Display Risk Level indicators (High/Medium/Low) with distinct visual styling
    - Display Policy Violations (rule name, resource, description)
    - Display Cost Estimation data when enable_cost_analysis is enabled
    - Display execution logs in scrollable panel
    - Real-time status updates via SSE during execution
    - _Requirements: 16.2.1, 16.2.2, 16.2.3, 16.2.4, 16.2.5, 16.2.6, 16.2.7_

  - [x] 19.4 Implement Environment Selector and theme
    - Implement Environment Selector with clear labels for dev/qa/staging/prod
    - Persist selection across navigation within session
    - Visually distinguish environments with distinct labels/color coding
    - Implement white-based minimal theme (#FFFFFF background, #F7F8FA surfaces, #E5E7EB borders)
    - Implement dark mode toggle when dark_mode feature flag is enabled
    - Ensure responsive layout for desktop and tablet
    - _Requirements: 15.1, 15.2, 15.3, 15.5, 16.3.1, 16.3.2, 16.3.3, 21.1, 21.2, 21.3, 21.4, 21.5_

  - [ ]* 19.5 Write property tests for frontend data logic
    - **Property 31: Dashboard filter correctness** — Filtered results contain exactly runs matching all filter criteria
    - **Validates: Requirements 16.1.2, 30.1**
    - **Property 32: Dashboard metrics correctness** — total_runs = count(all); failure_count = count(Failed); success_rate = count(Success)/total
    - **Validates: Requirements 16.1.3**
    - **Property 45: Text search correctness** — Search by run ID/repo/commitSha returns matching runs; non-matching excluded
    - **Validates: Requirements 30.2**


- [x] 20. CI/CD templates
  - [x] 20.1 Create GitHub Actions workflow template
    - Create `.github/workflows/terraform-validation.yml`
    - Trigger on pull request events
    - Call POST /api/v1/runs with repository reference, commit SHA, and target environment
    - Poll for result or use webhook callback
    - Block merge on fail status (policy violations or High risk)
    - _Requirements: 12.1, 12.2, 12.3, 12.4, 12.5_

  - [x] 20.2 Create GitLab CI template
    - Create `.gitlab-ci.yml` template
    - Trigger on merge request events
    - Same API integration pattern as GitHub Actions
    - _Requirements: 12.5_

- [x] 21. Checkpoint — Full integration verification
  - Ensure `dotnet build` succeeds for the entire solution
  - Verify frontend builds with `npm run build` in packages/frontend
  - Ensure all tests pass, ask the user if questions arise.

- [x] 22. Unit tests for all layers
  - [ ]* 22.1 Write unit tests for Domain layer
    - Test EnvironmentName Parse/TryParse with valid and invalid inputs
    - Test PlatformException hierarchy HTTP status code mapping
    - _Requirements: 1.4, 34.2_

  - [ ]* 22.2 Write unit tests for ConfigManager
    - Test YAML vs JSON format loading
    - Test feature flag defaults
    - Test environment selector validation
    - Test AWS account config loading
    - _Requirements: 9.1, 9.2, 9.3_

  - [ ]* 22.3 Write unit tests for ExecutionEngine
    - Test timeout enforcement with specific durations
    - Test Runner container configuration
    - Test credential injection edge cases
    - Test Process.Kill on timeout
    - _Requirements: 2.6, 38.3_

  - [ ]* 22.4 Write unit tests for PlanAnalyzer
    - Test empty plan (no changes)
    - Test plan with only no-op actions
    - _Requirements: 5.1_

  - [ ]* 22.5 Write unit tests for PolicyEngine
    - Test compliance confirmation when all checks pass
    - Test empty policy set
    - _Requirements: 6.7_

  - [ ]* 22.6 Write unit tests for CostEstimator
    - Test zero-cost changes
    - Test negative deltas (cost decrease)
    - _Requirements: 8.2, 8.4_

  - [ ]* 22.7 Write unit tests for ReportGenerator
    - Test Markdown and JSON format output
    - Test reports with optional sections omitted
    - _Requirements: 13.7_

  - [ ]* 22.8 Write unit tests for API controllers
    - Test 400/401/403/404/429 responses
    - Test health check endpoint
    - Test model validation errors
    - _Requirements: 14.2, 14.3, 14.6, 35.4_

  - [ ]* 22.9 Write unit tests for Redis services
    - Test CacheManager expiration and key collision resistance
    - Test RateLimiter window boundary edge cases
    - Test QueueManager FIFO ordering
    - _Requirements: 18.4, 26.1, 28.1_

  - [ ]* 22.10 Write unit tests for WebhookManager
    - Test webhook registration validation
    - Test HMAC-SHA256 signature generation
    - Test max retry exhaustion
    - _Requirements: 29.1, 29.4_

  - [ ]* 22.11 Write unit tests for remaining services
    - Test CredentialManager expired credential handling, invalid role ARN format
    - Test SearchService empty result sets, pagination boundary cases
    - Test DriftDetector clean infrastructure (no drift), all resources drifted
    - Test ObservabilityService metric value validation, span nesting edge cases
    - _Requirements: 24.1, 30.1, 31.3, 32.1_

- [x] 23. Final checkpoint — Ensure all tests pass
  - Run `dotnet build` for entire solution
  - Run `dotnet test` for all test projects
  - Verify frontend builds
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation
- Property tests (49 total) validate universal correctness properties from the design document using xUnit + FsCheck
- Unit tests validate specific examples and edge cases
- The frontend (React + Vite) is retained from the original project and updated for the new .NET API
- .NET Aspire orchestrates local development with PostgreSQL, Redis, and LocalStack
- All AWS interactions route through AwsClientFactory for LocalStack/real AWS switching
