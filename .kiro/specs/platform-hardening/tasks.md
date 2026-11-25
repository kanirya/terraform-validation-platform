# Implementation Plan: Platform Hardening

## Overview

This plan raises the Terraform Validation Platform to enterprise operational maturity across nine capability areas. Work follows the platform's clean architecture (`Domain → Application → Infrastructure → Api`, plus `Workers` and the React/Tauri frontend): shared contracts and domain models are built first, then each capability is layered on top, and everything is wired together with no orphaned code.

Every external integration introduced here (OpenTelemetry, Sentry, KMS/Key Vault, Infracost, OPA) is **optional and fail-safe**. Each engine slots in behind an existing abstraction (`ICostEstimatorService`, `IPolicyEngine`, `IAuditLogger`) and preserves existing data contracts. When an integration is unconfigured or unreachable, the platform continues serving core functions and surfaces a non-fatal degraded status rather than failing a request or run.

Test projects follow the design's Testing Strategy:
- `tests/TerraformValidation.Tests.Property` — FsCheck + xUnit, minimum 100 iterations per property.
- `tests/TerraformValidation.Tests.Integration` — xUnit with Testcontainers PostgreSQL for RLS/outbox/readiness.
- `tests/TerraformValidation.Tests.Unit` — xUnit examples and contract snapshots.
- Frontend property tests use vitest + fast-check in `packages/frontend`.

Every property test sub-task is optional (`*`), tagged `Feature: platform-hardening, Property N`, and annotated with the requirements clause it validates.

## Tasks

- [x] 1. Foundation: shared contracts, domain models, and test scaffolding
  - [x] 1.1 Create test projects and testing scaffolding
    - Add `tests/TerraformValidation.Tests.Property` (FsCheck + xUnit), `tests/TerraformValidation.Tests.Integration` (xUnit + Testcontainers PostgreSQL), and `tests/TerraformValidation.Tests.Unit` (xUnit); reference the appropriate source projects
    - Add `fast-check` to `packages/frontend` dev dependencies (vitest already present)
    - Establish the shared FsCheck test tag convention `Feature: platform-hardening, Property {N}: {title}` and 100-iteration default
    - _Requirements: 18.2, 18.4_
  - [x] 1.2 Add configuration option types
    - Add `ObservabilityOptions`, `CostEstimation`, `Policy`, and `Secrets` options classes in `Application/Configuration`, all optional (absence ⇒ graceful degradation)
    - Add the matching `appsettings.json` sections (all nullable/defaulted)
    - _Requirements: 1.4, 2.5, 4.2, 12.2, 15.5, 16.1_
  - [x] 1.3 Define shared domain models and value records
    - Add `OutboxMessage`, `WrappedDek`, `ProtectedSecret`, `ValidateDiagnostic`/`ValidateResult`, and any `PolicyEvaluationResult`/`CostBreakdown` factory helpers (`Unavailable`, `Skipped`) needed by the engines
    - Keep existing `CostBreakdown` and policy result shapes unchanged
    - _Requirements: 6.5, 12.5, 15.3, 16.4, 19.2_
  - [x] 1.4 Define Application-layer interfaces
    - Add `IOutboxWriter`, `IOutboxDrainer`, `IOutboxMessageHandler`, `IProcessedEventStore`, `IOrgContextAccessor`, `IKmsProvider`, `ISecretProtector`, and `ITerraformValidateService` in `Application/Interfaces`
    - _Requirements: 6.1, 6.4, 7.1, 10.1, 12.1, 12.4, 19.1_

- [x] 2. Observability: tracing, metrics, structured logging, error tracking, health
  - [x] 2.1 Register OpenTelemetry tracing + metrics and expose /metrics
    - Add `ObservabilityRegistration.AddPlatformObservability` with ASP.NET Core + Npgsql instrumentation always on; register the OTLP exporter only when `OtlpEndpoint` is set; map the Prometheus `/metrics` endpoint only when `MetricsEnabled`; wire into `Program.cs`
    - Attach `Trace_Id` to the response context per inbound request
    - Graceful: unconfigured or unreachable exporter never fails a request
    - _Requirements: 1.1, 1.2, 1.4, 1.5, 2.1, 2.5_
  - [x] 2.2 Add HTTP and worker metric instruments
    - Record `http.server.request.count`, `.duration`, `.errors` tagged by route, and a worker `outcome` (success/failure) counter
    - _Requirements: 2.2, 2.3_
  - [x] 2.3 Add Serilog JSON logging with correlation/trace enrichers and correlation middleware
    - Configure Serilog JSON formatter; add enrichers pulling `Correlation_Id` (HttpContext/AsyncLocal) and `Trace_Id` (`Activity.Current`); add correlation middleware that assigns/propagates `Correlation_Id`; wire into `Program.cs`
    - _Requirements: 3.1, 3.2, 3.3_
  - [x]* 2.4 Write property test for structured-log enrichment
    - **Property 25: Structured-log correlation and trace enrichment**
    - **Feature: platform-hardening, Property 25**
    - **Validates: Requirements 3.2, 3.3**
  - [x] 2.5 Add optional Sentry error tracking with secret-scrubbing BeforeSend
    - Register Sentry only when `SentryDsn` is set; capture unhandled exceptions with `Correlation_Id`/`Trace_Id`; `BeforeSend` strips `Managed_Secret` values; unreachable DSN logs locally and continues; wire into `Program.cs`
    - _Requirements: 4.1, 4.2, 4.3, 4.4_
  - [x]* 2.6 Write property test for no secret leakage in outbound/diagnostic surfaces
    - **Property 26: No secret leakage in outbound/diagnostic surfaces**
    - **Feature: platform-hardening, Property 26**
    - **Validates: Requirements 4.4, 5.4**
  - [x] 2.7 Add health and readiness endpoints
    - `/health` liveness while running; `/health/ready` aggregates Npgsql + Redis checks and lists each unavailable dependency; neither emits credentials or secret values; wire into `Program.cs`
    - _Requirements: 5.1, 5.2, 5.3, 5.4_
  - [x]* 2.8 Write property test for readiness aggregation
    - **Property 27: Readiness aggregation correctness**
    - **Feature: platform-hardening, Property 27**
    - **Validates: Requirements 5.3**

- [x] 3. Checkpoint - Observability
  - Ensure all tests pass, ask the user if questions arise.

- [x] 4. Durable transactional outbox and audit re-backing
  - [x] 4.1 Add EF Core migrations for outbox tables
    - Migrations `AddOutboxMessages` (+ indexes, `correlation_id`/`trace_context` columns), `AddDeadLetterMessages`, `AddProcessedEvents`; add DbSets/model config
    - _Requirements: 6.1, 6.5, 7.1, 8.3_
  - [x] 4.2 Implement IOutboxWriter (transactional enqueue)
    - Enlist the outbox row in the current EF Core change-tracker so it persists iff the enclosing `SaveChanges`/transaction commits; register in Infrastructure DI
    - _Requirements: 6.1, 6.2_
  - [x]* 4.3 Write property test for outbox transactional atomicity
    - **Property 1: Outbox transactional atomicity** (Testcontainers PostgreSQL integration)
    - **Feature: platform-hardening, Property 1**
    - **Validates: Requirements 6.1, 6.2**
  - [x] 4.4 Implement IOutboxDrainer (claim, order, mark, fail with backoff/dead-letter)
    - Claim pending ordered by `(aggregate_id, sequence)` respecting `next_retry_at`; `MarkDeliveredAsync`; `ApplyFailureAsync` reusing the existing `CalculateRetryDelay` (`2^(N-1)` s, `MaxRetries = 5`) and moving to `dead_letter_messages` when the budget is exhausted
    - _Requirements: 6.4, 7.2, 7.3, 8.1, 8.2, 8.3_
  - [x] 4.5 Implement IProcessedEventStore idempotency ledger
    - `TryMarkProcessedAsync(eventId, consumer)` returns false when already processed
    - _Requirements: 7.1_
  - [x]* 4.6 Write property test for at-least-once delivery with idempotent end-state
    - **Property 2: At-least-once delivery with idempotent end-state equivalence**
    - **Feature: platform-hardening, Property 2**
    - **Validates: Requirements 6.4, 6.5, 7.1, 7.3**
  - [x]* 4.7 Write property test for per-aggregate ordering
    - **Property 3: Per-aggregate ordering**
    - **Feature: platform-hardening, Property 3**
    - **Validates: Requirements 7.2**
  - [x]* 4.8 Write property test for exponential backoff schedule
    - **Property 4: Exponential backoff schedule**
    - **Feature: platform-hardening, Property 4**
    - **Validates: Requirements 8.1, 8.2**
  - [x]* 4.9 Write property test for dead-letter after retry budget
    - **Property 5: Dead-letter after retry budget**
    - **Feature: platform-hardening, Property 5**
    - **Validates: Requirements 8.3**
  - [x] 4.10 Add OutboxDrainBackgroundService and register it
    - Scoped-polling `BackgroundService` in `Workers` that claims batches, dispatches to `IOutboxMessageHandler` by `EventType`, marks delivered or applies failure; register in `Program.cs`
    - _Requirements: 6.3, 6.4_
  - [x] 4.11 Integrate transactional outbox writes into run state changes
    - Enqueue domain events (e.g., `run.applied`) in the same transaction as the state change in `PipelineOrchestrator.cs`
    - _Requirements: 6.1, 6.2_
  - [x] 4.12 Add outbox pending and dead-letter queue-depth gauges
    - Observable gauges `outbox.pending.count` and `deadletter.count` sourced from table counts
    - _Requirements: 2.4, 8.4_
  - [x]* 4.13 Write property test for queue-depth gauge equals table count
    - **Property 6: Queue-depth gauge equals table count**
    - **Feature: platform-hardening, Property 6**
    - **Validates: Requirements 2.4, 8.4**
  - [x] 4.14 Re-back audit export through the outbox
    - Route `IAuditLogger.LogAsync` writes through the outbox (`event_type = "audit.entry"`) in the same transaction; add `AuditExportOutboxHandler` reusing existing `IExportDestination` S3/CloudWatch/SIEM delivery
    - _Requirements: 8.5_
  - [x]* 4.15 Write property test for audit-export delivery equivalence
    - **Property 7: Audit-export delivery equivalence (model-based)**
    - **Feature: platform-hardening, Property 7**
    - **Validates: Requirements 8.5**
  - [x] 4.16 Propagate trace/correlation across the outbox
    - Populate `correlation_id`/`trace_context` (W3C `traceparent`) on enqueue; drain worker adopts the record's `Correlation_Id` and links its span to the originating trace
    - _Requirements: 1.3, 3.4_
  - [x]* 4.17 Write property test for trace/correlation propagation across the outbox
    - **Property 24: Trace/correlation propagation across the outbox**
    - **Feature: platform-hardening, Property 24**
    - **Validates: Requirements 1.3, 3.4**
  - [x]* 4.18 Write outbox restart integration test
    - Testcontainers PostgreSQL: pending records before restart resume delivery afterward
    - _Requirements: 6.3_

- [x] 5. Checkpoint - Durable outbox
  - Ensure all tests pass, ask the user if questions arise.

- [x] 6. Tenant isolation: RLS + per-request organization context
  - [x] 6.1 Implement IOrgContextAccessor
    - Resolve `CurrentOrg` from the authenticated JWT org claim (or worker-assigned)
    - _Requirements: 10.1_
  - [x] 6.2 Implement and register OrgContextConnectionInterceptor
    - On connection open, `SELECT set_config('app.current_org', @org, false)` (parameterized); on release, reset to empty to prevent pooled-connection leakage; register on the DbContext connection options
    - _Requirements: 10.1, 10.2_
  - [x] 6.3 Add EnableRowLevelSecurity migration
    - `ENABLE`/`FORCE ROW LEVEL SECURITY` + `CREATE POLICY` (USING + WITH CHECK on `app.current_org`) for every org-scoped table; add a dedicated migration role granted `BYPASSRLS`; runtime role has no bypass
    - _Requirements: 9.1, 9.2, 9.3, 9.4_
  - [x] 6.4 Add org-context middleware to the request pipeline
    - Establish `IOrgContextAccessor.CurrentOrg` from the JWT org claim before database access; wire into `Program.cs`
    - _Requirements: 10.1, 10.2_
  - [x] 6.5 Add OrgContextScope helper for background services
    - Allow workers to set the org context explicitly before touching org-scoped tables
    - _Requirements: 10.3_
  - [x]* 6.6 Write property test for RLS cross-tenant read denial
    - **Property 8: RLS cross-tenant read denial** (Testcontainers PostgreSQL integration)
    - **Feature: platform-hardening, Property 8**
    - **Validates: Requirements 9.2, 9.3, 10.4, 11.1, 11.3**
  - [x]* 6.7 Write property test for RLS cross-tenant write denial
    - **Property 9: RLS cross-tenant write denial** (Testcontainers PostgreSQL integration)
    - **Feature: platform-hardening, Property 9**
    - **Validates: Requirements 9.4, 11.2**
  - [x]* 6.8 Write property test for org-context isolation across pooled connections
    - **Property 10: Org-context isolation across pooled connections** (Testcontainers PostgreSQL integration)
    - **Feature: platform-hardening, Property 10**
    - **Validates: Requirements 10.1, 10.2**
  - [x]* 6.9 Write RLS smoke integration test
    - Assert every org-scoped table has RLS enabled with a policy present (Testcontainers)
    - _Requirements: 9.1_
  - [x]* 6.10 Write cross-tenant access integration test
    - Query an org-scoped table without an application-level org filter and confirm only the current org's rows return
    - _Requirements: 11.3_

- [x] 7. Secrets: envelope encryption, rotation, and migration
  - [x] 7.1 Implement IKmsProvider providers and selection
    - `AwsKmsProvider`, `AzureKeyVaultProvider`, `LocalDevKmsProvider` with `Wrap`/`Unwrap`/`Rewrap`; select by `Secrets.KmsProvider`; register in Infrastructure DI
    - _Requirements: 12.2_
  - [x] 7.2 Implement ISecretProtector envelope encryption
    - `ProtectAsync` generates a fresh per-secret DEK, encrypts with AES-256-GCM, wraps the DEK; persist ciphertext + wrapped DEK + KEK key id/version only; `UnprotectAsync` reverses; no static application-wide key
    - _Requirements: 12.1, 12.3, 12.4, 12.5_
  - [x]* 7.3 Write property test for envelope encryption round-trip
    - **Property 11: Envelope encryption round-trip**
    - **Feature: platform-hardening, Property 11**
    - **Validates: Requirements 12.1, 12.4, 12.5**
  - [x]* 7.4 Write property test for no static application-wide key
    - **Property 12: No static application-wide key**
    - **Feature: platform-hardening, Property 12**
    - **Validates: Requirements 12.3**
  - [x] 7.5 Implement key rotation (RewrapAsync + version handling)
    - `RewrapAsync` re-wraps the DEK under the current KEK version without touching ciphertext; reads decrypt using the KEK version recorded on the row so versions coexist
    - _Requirements: 13.1, 13.2, 13.3_
  - [x]* 7.6 Write property test for key-rotation re-wrap preserving plaintext
    - **Property 13: Key-rotation re-wrap preserves plaintext**
    - **Feature: platform-hardening, Property 13**
    - **Validates: Requirements 13.1, 13.2, 13.3**
  - [x] 7.7 Add AddManagedSecretColumns migration
    - Add `secret_ciphertext`/`secret_nonce`/`secret_auth_tag`/`dek_wrapped`/`kek_key_id`/`kek_version`/`secret_migrated` columns to `ai_api_keys`, `sso_configurations`, and `export_destinations` secret fields, coexisting with legacy columns
    - _Requirements: 12.5, 14.2_
  - [x] 7.8 Implement SecretMigrationBackgroundService
    - Read legacy values, protect and write new columns, mark migrated; record and skip individual failures; leave unmigrated rows readable; report migrated/failed counts
    - _Requirements: 14.1, 14.2, 14.3, 14.4_
  - [x]* 7.9 Write property test for secret migration completeness
    - **Property 14: Secret migration completeness**
    - **Feature: platform-hardening, Property 14**
    - **Validates: Requirements 14.1, 14.2, 14.3, 14.4**
  - [x] 7.10 Refactor existing secret read/use sites through ISecretProtector
    - Route AI provider key, SSO client secret, and export-destination credential read/use sites through `ISecretProtector.UnprotectAsync`, transparently handling migrated and not-yet-migrated rows
    - _Requirements: 12.4, 14.2_
  - [x]* 7.11 Write unit test for KMS provider selection
    - AwsKms/AzureKeyVault/LocalDev resolve correctly from configuration
    - _Requirements: 12.2_

- [x] 8. Checkpoint - Tenant isolation and secrets
  - Ensure all tests pass, ask the user if questions arise.

- [x] 9. Infracost cost estimation engine
  - [x] 9.1 Implement InfracostCostEstimator : ICostEstimatorService
    - Feed plan JSON to `infracost breakdown --format json` (or Cloud API); map line items into `ResourceTypeGroup`/`ResourceCostLine` with total/previous/delta/currency; return `CostBreakdown.Unavailable(...)` with a reason when the binary/API key is absent or estimation errors, never throwing to the caller; preserve the existing `CostBreakdown` contract
    - _Requirements: 15.1, 15.2, 15.3, 15.4, 15.5_
  - [x] 9.2 Wire Infracost engine selection by configuration
    - Select `InfracostCostEstimator` behind `ICostEstimatorService` via `CostEstimation.Engine`, leaving UI and callers unchanged; wire into `Program.cs`
    - _Requirements: 15.1, 15.5_
  - [x]* 9.3 Write property test for Infracost cost mapping arithmetic
    - **Property 15: Infracost cost mapping arithmetic consistency**
    - **Feature: platform-hardening, Property 15**
    - **Validates: Requirements 15.1, 15.2**
  - [x]* 9.4 Write property test for Infracost graceful-unavailable
    - **Property 16: Infracost graceful-unavailable never fails the run**
    - **Feature: platform-hardening, Property 16**
    - **Validates: Requirements 15.3, 15.4**

- [x] 10. OPA policy evaluation engine
  - [x] 10.1 Implement OpaPolicyEngine : IPolicyEngine
    - Evaluate plan JSON against Rego (embedded OPA/WASM or `opa`/`conftest` binary); map outcomes to `PolicySeverity` and the existing overall status strings so hard-mandatory failures apply the same enforcement; return `PolicyEvaluationResult.Skipped(...)` with a reason when unavailable, never failing the run
    - _Requirements: 16.1, 16.2, 16.3, 16.4, 16.5_
  - [x] 10.2 Wire OPA engine selection by configuration
    - Select `OpaPolicyEngine` behind `IPolicyEngine` via `Policy.Engine`, leaving callers unchanged; wire into `Program.cs`
    - _Requirements: 16.1_
  - [x]* 10.3 Write property test for OPA result mapping and overall-status precedence
    - **Property 17: OPA result mapping and overall-status precedence**
    - **Feature: platform-hardening, Property 17**
    - **Validates: Requirements 16.2, 16.3, 16.5**
  - [x]* 10.4 Write property test for OPA graceful-skip
    - **Property 18: OPA graceful-skip never fails the run**
    - **Feature: platform-hardening, Property 18**
    - **Validates: Requirements 16.4**
  - [x]* 10.5 Write OPA evaluation integration test
    - Evaluate a representative plan against sample Rego policies
    - _Requirements: 16.1_

- [x] 11. Checkpoint - Engines
  - Ensure all tests pass, ask the user if questions arise.

- [x] 12. CI security and supply-chain workflows
  - [x] 12.1 Add CodeQL SAST workflow
    - GitHub Actions workflow running CodeQL against platform source on each pull request; report findings at/above threshold
    - _Requirements: 17.1, 17.6_
  - [x] 12.2 Add dependency vulnerability scanning workflow
    - `dotnet list package --vulnerable` / `npm audit` (or Dependabot) against declared dependencies; report threshold findings
    - _Requirements: 17.2, 17.6_
  - [x] 12.3 Add container image scanning workflow
    - Trivy or Grype scan of built container images; report threshold findings
    - _Requirements: 17.3, 17.6_
  - [x] 12.4 Add IaC scanning workflow
    - tfsec or checkov against the platform's own infrastructure code; report threshold findings
    - _Requirements: 17.4, 17.6_
  - [x] 12.5 Add SBOM generation workflow
    - Syft/CycloneDX SBOM for build artifacts
    - _Requirements: 17.5_
  - [x]* 12.6 Write CI workflow smoke test
    - Assert required jobs (CodeQL, dependency scan, container scan, tfsec/checkov, SBOM) are present and valid
    - _Requirements: 17.1, 17.2, 17.3, 17.4, 17.5_

- [x] 13. Testing maturity: Playwright E2E and k6 load scripts
  - [x] 13.1 Add Playwright E2E specs
    - Set up Playwright under `e2e/`; specs for login, workspace creation, run triggering, and the editor; each reports pass/fail
    - _Requirements: 18.1, 18.2_
  - [x] 13.2 Add k6 load-test scripts
    - Scripts under `load/` targeting key API endpoints, emitting throughput, latency, and error-rate
    - _Requirements: 18.3, 18.4_
  - [x]* 13.3 Add E2E/load smoke check
    - Verify Playwright specs and k6 scripts exist and are runnable/reportable
    - _Requirements: 18.2, 18.4_

- [x] 14. Outstanding fixes: validate diagnostics, terminal hardening, desktop build
  - [x] 14.1 Implement terraform validate endpoint
    - `ITerraformValidateService` + controller `GET /api/v1/workspaces/{id}/code/validate`: resolve the workspace dir via `IWorkspacePathResolver`, run `terraform validate -json`, map each diagnostic to the exact frontend `Diagnostic` shape (`line == startLineNumber`, `column == startColumn`); empty collection when clean; typed error result when validate cannot run
    - _Requirements: 19.1, 19.2, 19.4, 19.5_
  - [x]* 14.2 Write property test for validate diagnostic shape
    - **Property 19: Validate diagnostic shape** (backend, FsCheck)
    - **Feature: platform-hardening, Property 19**
    - **Validates: Requirements 19.2, 19.4**
  - [x]* 14.3 Write property test for validate failure yielding a typed error
    - **Property 20: Validate failure yields a typed error, never malformed diagnostics**
    - **Feature: platform-hardening, Property 20**
    - **Validates: Requirements 19.5**
  - [x] 14.4 Wire validate results into the Problems panel in IDE.tsx
    - Fetch validate diagnostics and pass them to `<ProblemsPanel extraDiagnostics={validateDiagnostics} />`; rely on the existing `mergeDiagnostics` union (no `ProblemsPanel` internal change)
    - _Requirements: 19.3_
  - [x]* 14.5 Write frontend property test for diagnostic merge
    - **Property 19: Validate diagnostic shape** (frontend merge, vitest + fast-check)
    - **Feature: platform-hardening, Property 19**
    - **Validates: Requirements 19.2, 19.3**
  - [x] 14.6 Harden the terminal PTY sandbox
    - Build the child environment from an allowlist (never inherit parent env wholesale; exclude platform secret env vars); enforce `Command_Allow_List` default-deny posture; confine referenced paths through `IWorkspacePathResolver.TryResolvePath`, denying paths outside the workspace
    - _Requirements: 20.1, 20.2, 20.3, 20.4_
  - [x]* 14.7 Write property test for terminal secret-env exclusion
    - **Property 21: Terminal secret-env exclusion**
    - **Feature: platform-hardening, Property 21**
    - **Validates: Requirements 20.1**
  - [x]* 14.8 Write property test for terminal command allowlist posture
    - **Property 22: Terminal command allowlist posture**
    - **Feature: platform-hardening, Property 22**
    - **Validates: Requirements 20.2**
  - [x]* 14.9 Write property test for terminal path confinement
    - **Property 23: Terminal path confinement**
    - **Feature: platform-hardening, Property 23**
    - **Validates: Requirements 20.3, 20.4**
  - [x] 14.10 Write the terminal threat-model document
    - `docs/terminal-threat-model.md` describing the trust boundary (untrusted terminal input vs. trusted host), excluded secrets, and confinement guarantees
    - _Requirements: 20.5_
  - [x] 14.11 Fix desktop build for paths with spaces
    - Add a pinned `rust-toolchain.toml` (`channel = "stable-x86_64-pc-windows-msvc"`) and/or `build.rs`/`tauri.conf.json` adjustment avoiding the GNU `windres` path-with-spaces failure; document required build config and prerequisites (verification treated as environment-dependent)
    - _Requirements: 21.1, 21.2, 21.3_

- [ ] 15. Final checkpoint
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for a faster MVP; they cover property, unit, integration, smoke, E2E, and load tests.
- Every property test references a specific correctness property from the design, is tagged `Feature: platform-hardening, Property N`, and lists the requirements clause it validates.
- Backend properties use FsCheck in `tests/TerraformValidation.Tests.Property`; RLS/outbox properties that require a real database use Testcontainers PostgreSQL integration tests; the frontend merge property (P19) uses vitest + fast-check.
- Every external integration (OTel, Sentry, KMS, Infracost, OPA) is registered only when configured and degrades gracefully when unreachable — never failing a request or run.
- Checkpoints provide incremental validation between capability blocks.

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1", "1.2", "1.3"] },
    { "id": 1, "tasks": ["1.4"] },
    { "id": 2, "tasks": ["2.1", "4.1", "6.1", "7.1", "9.1", "10.1", "14.1", "14.6", "14.10", "14.11", "12.1", "12.2", "12.3", "12.4", "12.5", "13.1", "13.2"] },
    { "id": 3, "tasks": ["6.4", "2.2", "4.2", "4.4", "4.5", "6.3", "7.2", "9.3", "9.4", "10.3", "10.4", "10.5", "12.6", "13.3", "14.2", "14.3", "14.4"] },
    { "id": 4, "tasks": ["2.3", "4.3", "4.6", "4.7", "4.8", "4.9", "4.11", "4.12", "6.5", "7.3", "7.4", "7.5", "7.7", "7.11", "14.5"] },
    { "id": 5, "tasks": ["2.4", "2.5", "4.13", "6.2", "7.6", "7.8", "7.10"] },
    { "id": 6, "tasks": ["2.6", "2.7", "6.6", "6.7", "6.8", "6.9", "6.10", "7.9"] },
    { "id": 7, "tasks": ["2.8", "4.10"] },
    { "id": 8, "tasks": ["4.14", "4.16", "4.18", "9.2"] },
    { "id": 9, "tasks": ["4.15", "4.17", "10.2"] }
  ]
}
```
