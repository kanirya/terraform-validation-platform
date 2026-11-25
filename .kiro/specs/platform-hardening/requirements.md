# Requirements Document

## Introduction

The Platform Hardening feature raises the Terraform Validation Platform to enterprise operational maturity by adding cross-cutting observability, durable eventing, defense-in-depth tenant isolation, envelope-based secrets management, and pluggable engines for cost estimation (Infracost) and policy evaluation (Open Policy Agent). It also adds CI security/supply-chain workflows, automated end-to-end and load testing, and resolves a set of outstanding fixes carried over from the `enterprise-platform-complete` and `vscode-grade-editor` specs.

The overriding design principle is **graceful degradation**: every external integration (OpenTelemetry, Sentry, KMS/Key Vault, Infracost, OPA) is optional. When an integration is not configured or is unreachable, the platform SHALL continue to serve its core functions and SHALL surface a clear, non-fatal status rather than failing a request or a run.

All requirements are written to be implementable on the existing stack: .NET/C# clean architecture (Domain → Application → Infrastructure → Api), React 18 + TypeScript + Vite frontend, PostgreSQL via EF Core, Redis, and Docker. New engines integrate behind the platform's existing service abstractions (`ICostEstimatorService`, `IPolicyEngine`, `IAuditLogger`) and preserve existing data contracts (`CostBreakdown`, policy result shapes, the frontend `ProblemsPanel.extraDiagnostics` contract).

## Glossary

- **Platform**: The Terraform Validation Platform, comprising the .NET API, background services, React frontend, and desktop (Tauri) shell.
- **API_Service**: The ASP.NET Core API layer that serves HTTP requests.
- **Background_Service**: A hosted `BackgroundService` (e.g., DriftDetectionBackgroundService, AuditExportBackgroundService, RetentionCleanupBackgroundService, and new Outbox drain workers).
- **Telemetry_Exporter**: A configurable OpenTelemetry exporter (traces and/or metrics) that sends telemetry to an external collector (e.g., OTLP endpoint) or Prometheus scrape target.
- **Metrics_Endpoint**: The Prometheus-compatible HTTP endpoint exposing platform metrics.
- **Error_Tracker**: A Sentry-compatible error-tracking integration that captures unhandled exceptions and error events.
- **Correlation_Id**: A unique identifier attached to a logical request or operation, propagated across the API and Background_Services and included in structured logs and traces.
- **Trace_Id**: The distributed-tracing identifier for an end-to-end operation spanning the API and Background_Services.
- **Health_Endpoint**: An HTTP endpoint reporting liveness of the Platform.
- **Readiness_Endpoint**: An HTTP endpoint reporting whether the Platform is ready to serve traffic (dependencies reachable).
- **Outbox**: A durable transactional outbox table in PostgreSQL that records domain events in the same database transaction as the state change that produced them, to be drained and delivered asynchronously.
- **Outbox_Worker**: A Background_Service that reads pending Outbox records and delivers them to their consumers with at-least-once semantics.
- **Idempotent_Consumer**: A consumer of Outbox events that produces the same end state when the same event is delivered more than once, keyed by the event's unique identifier.
- **Dead_Letter_Store**: A durable store (PostgreSQL table) that holds events or batches that have exhausted their retry budget.
- **Audit_Log_Exporter**: The existing component that delivers audit entries to external destinations (S3, CloudWatch, SIEM), to be re-backed by the Outbox.
- **RLS_Policy**: A PostgreSQL Row-Level Security policy applied to organization-scoped tables that restricts row visibility and mutation to the current organization context.
- **Org_Context**: The current organization identifier set on the PostgreSQL session for the duration of a request, used by RLS_Policies to filter rows.
- **KMS_Provider**: A pluggable key-management provider (AWS KMS, Azure Key Vault, or a Local_Dev_Provider) that wraps and unwraps data-encryption keys for envelope encryption.
- **Local_Dev_Provider**: A KMS_Provider implementation intended for local development that emulates envelope encryption without an external key service.
- **Envelope_Encryption**: A scheme where a per-secret data-encryption key (DEK) encrypts the secret, and the KMS_Provider encrypts (wraps) the DEK with a key-encryption key (KEK).
- **Managed_Secret**: A sensitive value stored at rest under Envelope_Encryption (AI provider API keys, SSO client secrets, export-destination credentials).
- **Key_Rotation**: The process of introducing a new KEK version and re-wrapping DEKs without re-encrypting the underlying secret payloads.
- **Infracost_Engine**: An implementation of the cost-estimation abstraction that uses the Infracost open-source tool (binary or API) to compute costs from Terraform plan JSON.
- **CostBreakdown**: The existing domain contract returned by `ICostEstimatorService`, including total/previous/delta monthly cost, currency, status (available/unavailable), an unavailable reason, and resource groups.
- **OPA_Engine**: An implementation of the policy-evaluation abstraction that uses Open Policy Agent (Rego policies, optionally via Conftest) to evaluate Terraform plan JSON.
- **Enforcement_Level**: The severity applied to a policy result: advisory, soft-mandatory, or hard-mandatory (existing `PolicySeverity`: Advisory, SoftMandatory, HardMandatory).
- **Problems_Panel**: The frontend `ProblemsPanel` component that renders diagnostics, accepting an `extraDiagnostics` prop of `Diagnostic[]`.
- **Validate_Diagnostic**: A diagnostic object produced by `terraform validate` and shaped to match the frontend `Diagnostic` contract consumed by `extraDiagnostics`.
- **PTY_Sandbox**: The integrated-terminal pseudo-terminal execution environment for a workspace, including its child-process environment, command allow-list, and working-directory confinement.
- **Command_Allow_List**: The set of commands permitted to run in the PTY_Sandbox.
- **Desktop_Crate**: The Tauri Rust crate under `packages/desktop/src-tauri`.
- **CI_Workflow**: A continuous-integration pipeline definition (e.g., GitHub Actions) that runs security and supply-chain checks.
- **SBOM**: A Software Bill of Materials enumerating the components and dependencies of a build artifact.
- **E2E_Test**: A Playwright end-to-end browser test exercising a critical UI flow.
- **Load_Test**: A k6 script that drives load against a platform API endpoint.

---

## Requirements

### Requirement 1: Distributed Tracing

**User Story:** As a platform operator, I want distributed traces across the API and background services, so that I can follow a single operation end-to-end and diagnose latency and failures.

#### Acceptance Criteria

1. WHERE a Telemetry_Exporter for traces is configured, THE API_Service SHALL create a trace span for each inbound HTTP request and attach the Trace_Id to the response context.
2. WHERE a Telemetry_Exporter for traces is configured, THE Background_Service SHALL create a trace span for each unit of work it processes.
3. WHEN an operation spans the API_Service and a Background_Service, THE Platform SHALL propagate the Trace_Id so that related spans share one trace.
4. WHERE no Telemetry_Exporter is configured, THE Platform SHALL disable trace export and SHALL continue to serve requests without error.
5. IF a configured Telemetry_Exporter is unreachable, THEN THE Platform SHALL continue processing requests and SHALL record a degraded-telemetry indicator without failing the request.

### Requirement 2: Metrics Exposure

**User Story:** As a platform operator, I want Prometheus-compatible metrics, so that I can monitor request rates, latency, errors, background job outcomes, and queue depths.

#### Acceptance Criteria

1. WHERE metrics are enabled, THE API_Service SHALL expose a Metrics_Endpoint in a Prometheus-compatible text format.
2. THE API_Service SHALL record request count, request latency, and error count for each HTTP route.
3. WHEN a Background_Service completes a unit of work, THE Background_Service SHALL record the outcome as a success or failure metric.
4. THE Platform SHALL record the current Outbox pending-record count as a queue-depth metric.
5. WHERE metrics are disabled by configuration, THE Platform SHALL not expose the Metrics_Endpoint and SHALL continue to serve requests without error.

### Requirement 3: Structured Logging with Correlation

**User Story:** As a platform operator, I want structured JSON logs that include correlation and trace identifiers, so that I can search and join logs across services.

#### Acceptance Criteria

1. THE Platform SHALL emit log entries in structured JSON format.
2. WHEN an HTTP request is received, THE API_Service SHALL assign a Correlation_Id and include the Correlation_Id in every log entry emitted while handling the request.
3. WHERE a Trace_Id exists for the current operation, THE Platform SHALL include the Trace_Id in each related log entry.
4. WHEN a Background_Service processes a unit of work triggered by an API request, THE Background_Service SHALL include the originating Correlation_Id in its log entries.

### Requirement 4: Error Tracking Integration

**User Story:** As a platform operator, I want unhandled errors reported to an error tracker, so that I can detect and triage failures in production.

#### Acceptance Criteria

1. WHERE an Error_Tracker is configured, WHEN an unhandled exception occurs in the API_Service or a Background_Service, THE Platform SHALL report the exception to the Error_Tracker with the Correlation_Id and Trace_Id when available.
2. WHERE no Error_Tracker is configured, THE Platform SHALL disable error reporting and SHALL continue operation without error.
3. IF the Error_Tracker is unreachable, THEN THE Platform SHALL record the failed report locally and SHALL continue processing the current operation.
4. THE Platform SHALL exclude Managed_Secret values from all data sent to the Error_Tracker.

### Requirement 5: Health and Readiness Endpoints

**User Story:** As a platform operator, I want health and readiness endpoints, so that orchestrators can determine liveness and route traffic only when dependencies are available.

#### Acceptance Criteria

1. THE API_Service SHALL expose a Health_Endpoint that returns a healthy status when the process is running.
2. WHEN the Readiness_Endpoint is called, THE API_Service SHALL report ready only if the PostgreSQL database and Redis are reachable.
3. IF a required dependency is unreachable, THEN THE Readiness_Endpoint SHALL report not-ready and SHALL include the name of each unavailable dependency.
4. THE Health_Endpoint SHALL exclude Managed_Secret values and connection credentials from its response.

### Requirement 6: Durable Transactional Outbox

**User Story:** As a platform operator, I want domain events persisted in a transactional outbox, so that events survive process crashes and restarts instead of being lost from in-memory buffers.

#### Acceptance Criteria

1. WHEN a state change produces a domain event, THE Platform SHALL write the event to the Outbox within the same PostgreSQL transaction as the state change.
2. IF the enclosing transaction is rolled back, THEN THE Platform SHALL not persist the corresponding Outbox record.
3. WHEN the Platform restarts, THE Outbox_Worker SHALL resume delivery of Outbox records that were pending before the restart.
4. THE Outbox_Worker SHALL deliver each Outbox record to its consumer with at-least-once semantics.
5. THE Platform SHALL assign each Outbox record a unique event identifier that is stable across delivery attempts.

### Requirement 7: Idempotent Delivery and Ordering

**User Story:** As a developer of an event consumer, I want at-least-once delivery with idempotent handling, so that duplicate deliveries do not cause duplicate side effects.

#### Acceptance Criteria

1. WHEN an Idempotent_Consumer receives an Outbox event whose event identifier was already processed, THE Idempotent_Consumer SHALL produce the same end state as processing the event exactly once.
2. WHEN the Outbox_Worker delivers records for a single aggregate, THE Outbox_Worker SHALL deliver them in ascending order of their persisted sequence.
3. WHEN an Outbox record is delivered successfully, THE Outbox_Worker SHALL mark the record as delivered so that the record is not delivered again during normal operation.

### Requirement 8: Retry, Backoff, and Dead-Letter Handling

**User Story:** As a platform operator, I want failed event deliveries retried with backoff and eventually dead-lettered, so that transient failures self-heal and permanent failures are isolated for inspection.

#### Acceptance Criteria

1. IF delivery of an Outbox record fails, THEN THE Outbox_Worker SHALL schedule a retry using exponential backoff consistent with the existing Audit_Log_Exporter retry semantics.
2. WHILE an Outbox record has retry attempts remaining, THE Outbox_Worker SHALL retry delivery after the scheduled backoff interval.
3. WHEN an Outbox record exhausts its configured retry budget, THE Outbox_Worker SHALL move the record to the Dead_Letter_Store and SHALL record the last failure reason.
4. THE Platform SHALL expose the count of records in the Dead_Letter_Store as a metric.
5. WHEN the Audit_Log_Exporter is migrated to the Outbox, THE Audit_Log_Exporter SHALL preserve its existing external delivery behavior for S3, CloudWatch, and SIEM destinations.

### Requirement 9: Database-Enforced Tenant Isolation

**User Story:** As a security engineer, I want PostgreSQL Row-Level Security on organization-scoped tables, so that tenant isolation is enforced by the database independent of application query filters.

#### Acceptance Criteria

1. THE Platform SHALL define an RLS_Policy on each organization-scoped table that restricts rows to the current Org_Context.
2. WHEN a query runs against an organization-scoped table without a matching Org_Context, THE database SHALL return no rows from other organizations.
3. IF an application query omits its organization filter, THEN the RLS_Policy SHALL still prevent rows belonging to other organizations from being returned.
4. WHEN an insert or update targets an organization-scoped table, THE RLS_Policy SHALL reject rows whose organization identifier does not match the current Org_Context.

### Requirement 10: Per-Request Organization Context

**User Story:** As a backend developer, I want the current organization set on the database session per request, so that RLS policies have the context they need to filter rows.

#### Acceptance Criteria

1. WHEN an authenticated request begins database access, THE API_Service SHALL set the Org_Context on the PostgreSQL session to the authenticated user's organization.
2. WHEN a request completes, THE API_Service SHALL reset the Org_Context so that the value does not leak to a subsequent request on a pooled connection.
3. WHEN a Background_Service processes work on behalf of an organization, THE Background_Service SHALL set the Org_Context to that organization before accessing organization-scoped tables.
4. IF no Org_Context is set for a session, THEN queries against organization-scoped tables SHALL return no organization-scoped rows.

### Requirement 11: Cross-Tenant Access Verification

**User Story:** As a security engineer, I want verification that cross-tenant access is denied even when an application filter is missing, so that I have defense-in-depth assurance.

#### Acceptance Criteria

1. WHEN a request authenticated for one organization attempts to read a record belonging to another organization, THE Platform SHALL deny access to that record.
2. WHEN a request authenticated for one organization attempts to modify a record belonging to another organization, THE Platform SHALL reject the modification.
3. THE Platform SHALL provide an automated test that queries an organization-scoped table without an application-level organization filter and confirms that only the current organization's rows are returned.

### Requirement 12: Envelope Encryption for Secrets at Rest

**User Story:** As a security engineer, I want secrets encrypted at rest using envelope encryption via a pluggable key provider, so that there is no static application-wide key protecting sensitive data.

#### Acceptance Criteria

1. WHEN the Platform stores a Managed_Secret, THE Platform SHALL encrypt the secret with a per-secret data-encryption key and SHALL wrap the data-encryption key using the configured KMS_Provider.
2. THE Platform SHALL support AWS KMS, Azure Key Vault, and a Local_Dev_Provider as selectable KMS_Provider implementations.
3. THE Platform SHALL NOT use a single static application-wide encryption key for Managed_Secrets.
4. WHEN the Platform reads a Managed_Secret, THE Platform SHALL unwrap the data-encryption key using the KMS_Provider and SHALL decrypt the secret.
5. THE Platform SHALL store the wrapped data-encryption key and the KMS_Provider key identifier alongside each encrypted Managed_Secret.

### Requirement 13: Key Rotation

**User Story:** As a security engineer, I want key rotation support, so that I can rotate key-encryption keys without decrypting and re-encrypting every stored secret payload.

#### Acceptance Criteria

1. WHEN a key rotation is initiated, THE Platform SHALL re-wrap existing data-encryption keys using the new key-encryption key version.
2. WHILE multiple key-encryption key versions exist, THE Platform SHALL decrypt Managed_Secrets using the key-encryption key version recorded for each secret.
3. WHEN a Managed_Secret is written after rotation, THE Platform SHALL wrap its data-encryption key using the current key-encryption key version.

### Requirement 14: Secret Migration Path

**User Story:** As a platform operator, I want existing stored secrets migrated to envelope encryption, so that previously stored credentials gain the same protection without manual re-entry.

#### Acceptance Criteria

1. WHEN the secret migration runs, THE Platform SHALL convert each existing stored secret to an envelope-encrypted Managed_Secret.
2. WHILE the migration is in progress, THE Platform SHALL continue to read secrets that have not yet been migrated.
3. IF migration of an individual secret fails, THEN THE Platform SHALL record the failure and SHALL continue migrating the remaining secrets.
4. WHEN the migration completes, THE Platform SHALL report the count of secrets migrated and the count of secrets that failed migration.

### Requirement 15: Infracost Cost Estimation Engine

**User Story:** As a workspace user, I want cost estimates produced by Infracost behind the existing cost abstraction, so that estimates are accurate while the existing contract and UI remain unchanged.

#### Acceptance Criteria

1. WHERE the Infracost_Engine is enabled, WHEN `ICostEstimatorService` estimates cost for a run, THE Infracost_Engine SHALL compute the estimate from the Terraform plan JSON and SHALL return a CostBreakdown.
2. THE Infracost_Engine SHALL populate the CostBreakdown with total monthly cost, previous monthly cost, delta monthly cost, currency, and resource groups consistent with the existing contract.
3. IF the Infracost binary or API key is absent, THEN THE Platform SHALL return a CostBreakdown with status unavailable and an unavailable reason, and SHALL not fail the run.
4. IF the Infracost_Engine returns an error while estimating, THEN THE Platform SHALL return a CostBreakdown with status unavailable and an unavailable reason, and SHALL not fail the run.
5. THE Platform SHALL preserve the existing CostBreakdown contract consumed by the cost-estimation UI.

### Requirement 16: OPA Policy Evaluation Engine

**User Story:** As a policy administrator, I want Open Policy Agent as a policy-evaluation option behind the existing policy abstraction, so that I can evaluate plans against Rego policies while preserving existing result shapes and enforcement levels.

#### Acceptance Criteria

1. WHERE the OPA_Engine is selected, WHEN `IPolicyEngine` evaluates a run, THE OPA_Engine SHALL evaluate the Terraform plan JSON against the configured Rego policies.
2. THE OPA_Engine SHALL map each policy outcome to an Enforcement_Level of advisory, soft-mandatory, or hard-mandatory consistent with the existing `PolicySeverity` values.
3. THE OPA_Engine SHALL return results in the existing policy result shape, including the overall status values passed, advisory_failed, soft_mandatory_failed, and hard_mandatory_failed.
4. IF the OPA_Engine is unavailable, THEN THE Platform SHALL record the policy evaluation as skipped with a reason and SHALL not fail the run solely due to OPA unavailability.
5. WHEN a hard-mandatory Rego policy fails, THE Platform SHALL apply the same enforcement outcome that the existing policy engine applies for a hard-mandatory failure.

### Requirement 17: CI Security and Supply-Chain Workflows

**User Story:** As a security engineer, I want CI workflows for SAST, dependency scanning, container scanning, IaC scanning, and SBOM generation, so that vulnerabilities in the platform and its supply chain are detected automatically.

#### Acceptance Criteria

1. THE CI_Workflow SHALL run static application security testing (CodeQL) against the platform source code on each pull request.
2. THE CI_Workflow SHALL run dependency vulnerability scanning against the platform's declared dependencies.
3. THE CI_Workflow SHALL run container image scanning against the platform's built container images.
4. THE CI_Workflow SHALL run infrastructure-as-code scanning (tfsec or checkov) against the platform's own infrastructure code.
5. THE CI_Workflow SHALL generate an SBOM for the platform's build artifacts.
6. IF a scan detects an issue at or above the configured severity threshold, THEN THE CI_Workflow SHALL report the issue in the pipeline results.

### Requirement 18: Automated End-to-End and Load Tests

**User Story:** As a quality engineer, I want Playwright end-to-end tests and k6 load-test scripts, so that critical UI flows and key API endpoints are verified automatically and under load.

#### Acceptance Criteria

1. THE Platform SHALL include E2E_Tests covering login, workspace creation, run triggering, and the editor.
2. WHEN an E2E_Test runs against a running Platform instance, THE E2E_Test SHALL report a pass or fail result for its flow.
3. THE Platform SHALL include Load_Test scripts targeting key API endpoints.
4. WHEN a Load_Test runs, THE Load_Test SHALL report request throughput, latency, and error-rate results for the targeted endpoints.

### Requirement 19: Workspace terraform validate Diagnostics

**User Story:** As an editor user, I want a workspace-scoped `terraform validate` endpoint whose results appear in the Problems panel, so that configuration errors surface in the UI I already use.

#### Acceptance Criteria

1. WHEN a client requests validation for a workspace, THE API_Service SHALL run `terraform validate` scoped to that workspace and SHALL return Validate_Diagnostics.
2. THE API_Service SHALL shape each Validate_Diagnostic to match the frontend `Diagnostic` contract consumed by the Problems_Panel `extraDiagnostics` prop.
3. WHEN validation results are returned, THE frontend SHALL supply the Validate_Diagnostics to the Problems_Panel via the `extraDiagnostics` prop.
4. IF `terraform validate` reports no problems, THEN THE API_Service SHALL return an empty diagnostics collection.
5. IF `terraform validate` cannot run for the workspace, THEN THE API_Service SHALL return an error result that identifies the failure without returning malformed diagnostics.

### Requirement 20: Integrated Terminal Security Hardening

**User Story:** As a security engineer, I want the integrated terminal sandbox hardened, so that terminal sessions cannot access platform secrets or escape their workspace directory.

#### Acceptance Criteria

1. WHEN the PTY_Sandbox spawns a child process, THE PTY_Sandbox SHALL provide a minimal child environment that excludes inherited platform secret environment variables.
2. WHERE the Command_Allow_List default posture is enforced, THE PTY_Sandbox SHALL execute only commands permitted by the Command_Allow_List.
3. WHEN a terminal command references a path, THE PTY_Sandbox SHALL confine file access to the workspace directory.
4. IF a terminal command attempts to access a path outside the workspace directory, THEN THE PTY_Sandbox SHALL deny the access.
5. THE Platform SHALL document the PTY_Sandbox threat model, including the trust boundary, the excluded secrets, and the confinement guarantees.

### Requirement 21: Desktop Build with Spaces in Path

**User Story:** As a desktop developer, I want the Desktop_Crate to build even when the workspace path contains spaces, so that the Tauri desktop application can be produced in the existing directory layout.

#### Acceptance Criteria

1. WHERE the workspace path contains spaces, THE Desktop_Crate build configuration SHALL avoid the GNU windres path-with-spaces failure by using the MSVC toolchain or an equivalent adjustment.
2. THE Platform SHALL document the desktop build configuration required to build the Desktop_Crate when the workspace path contains spaces.
3. WHERE actual desktop build verification depends on the local toolchain environment, THE Platform SHALL treat build verification as environment-dependent and SHALL document the prerequisites rather than asserting a guaranteed build.
