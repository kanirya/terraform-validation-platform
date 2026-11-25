# Design Document: Platform Hardening

## Overview

This design raises the Terraform Validation Platform to enterprise operational maturity across eight capability areas: observability (tracing, metrics, structured logging, error tracking, health/readiness), durable eventing (a transactional outbox with idempotent, ordered, retried, dead-lettered delivery), database-enforced tenant isolation (PostgreSQL Row-Level Security driven by per-request organization context), envelope-based secrets management (pluggable KMS providers with key rotation and a migration path), pluggable cost/policy engines (Infracost and Open Policy Agent behind the existing `ICostEstimatorService` and `IPolicyEngine` abstractions), CI security/supply-chain workflows, automated E2E/load testing, and a set of carried-over fixes (workspace `terraform validate` diagnostics, terminal sandbox hardening, desktop build-with-spaces).

The work fits the existing stack unchanged: .NET/C# clean architecture (Domain → Application → Infrastructure → Api), React 18 + TypeScript + Vite frontend, PostgreSQL via EF Core, Redis, Docker, and hosted `BackgroundService` workers. New engines slot in behind the platform's existing service interfaces and preserve existing data contracts (`CostBreakdown`, the policy result shapes, the frontend `Diagnostic`/`ProblemsPanel.extraDiagnostics` contract, and the `IAuditLogger` central write path).

### Overriding Principle: Graceful Degradation

Every external integration introduced here is **optional and fail-safe**. When an integration is unconfigured or unreachable:

- The platform continues to serve its core functions.
- The request or run is **not** failed solely because of the integration.
- A clear, non-fatal degraded-status indicator is surfaced (log field, metric, health detail, or a `status = unavailable`/`skipped` result).

This principle governs telemetry exporters, Sentry, KMS/Key Vault, Infracost, and OPA. It is expressed concretely in the Correctness Properties (e.g., "graceful-unavailable never fails the run") and enforced by tests.

### Key Design Decisions

1. **OpenTelemetry .NET SDK** for traces and metrics, with an **optional** OTLP exporter and a Prometheus scrape endpoint via `OpenTelemetry.Exporter.Prometheus.AspNetCore`. Instrumentation is registered unconditionally; exporters are registered only when configured.
2. **Serilog** for structured JSON logging, enriched with `Correlation_Id` and `Trace_Id` from the ambient `Activity`. Chosen over hand-rolled JSON so enrichment and sinks are declarative and battle-tested.
3. **Sentry .NET SDK** for error tracking, wired as an optional logging/exception sink with a `BeforeSend` scrubber that strips `Managed_Secret` values.
4. **ASP.NET Core HealthChecks** with `AspNetCore.HealthChecks.Npgsql` and `AspNetCore.HealthChecks.Redis` for `/health` (liveness) and `/health/ready` (readiness).
5. **PostgreSQL transactional outbox** (`outbox_messages`) written in the same EF Core `SaveChanges` transaction as the state change it accompanies, drained by an `OutboxDrainBackgroundService`. This replaces in-memory buffering as the durability substrate and **re-backs** the existing audit export path without changing its S3/CloudWatch/SIEM behavior.
6. **RLS as defense-in-depth**, not a replacement for application filters. Application query filters remain; RLS is a second, database-enforced boundary keyed on a session GUC `app.current_org`, set per request via an EF Core connection interceptor.
7. **Envelope encryption with a pluggable `IKmsProvider`** (AwsKms, AzureKeyVault, LocalDev). There is no single static application-wide key; each secret has its own DEK, wrapped by a KEK held in the KMS provider.
8. **Reuse existing abstractions for new engines.** `InfracostCostEstimator` implements `ICostEstimatorService`; `OpaPolicyEngine` implements `IPolicyEngine`. Selection is by configuration, so the UI and callers are unchanged.
9. **Reuse `IWorkspacePathResolver`** for terminal confinement rather than re-implementing traversal guards, keeping confinement logic in exactly one place.

## Architecture

```mermaid
graph TB
    subgraph Client
        WEB[React Web App]
        DESKTOP[Tauri Desktop Shell]
    end

    subgraph Api[API Layer - ASP.NET Core]
        MW[Correlation + Org-Context Middleware]
        CTRL[Controllers]
        HEALTH[/health + /health/ready/]
        METRICS[/metrics Prometheus/]
        VALIDATE[/api/v1/workspaces/id/code/validate/]
    end

    subgraph Cross[Cross-Cutting]
        OTEL[OpenTelemetry SDK<br/>traces + metrics]
        LOG[Serilog JSON + enrichers]
        SENTRY[Sentry SDK optional]
    end

    subgraph App[Application / Infrastructure]
        COST[ICostEstimatorService<br/>InfracostCostEstimator]
        POLICY[IPolicyEngine<br/>OpaPolicyEngine]
        SEC[ISecretProtector + IKmsProvider]
        OWRITE[IOutboxWriter]
        AUDIT[IAuditLogger]
        PTY[PTY Sandbox + IWorkspacePathResolver]
    end

    subgraph Workers[Hosted BackgroundServices]
        DRAIN[OutboxDrainBackgroundService]
        MIGRATE[SecretMigrationBackgroundService]
    end

    subgraph Data[PostgreSQL]
        ORG[(org-scoped tables + RLS)]
        OBX[(outbox_messages)]
        DLQ[(dead_letter_messages)]
        MSEC[(managed_secret columns)]
    end

    subgraph External[Optional External]
        OTLP[OTLP Collector]
        PROM[Prometheus]
        SENT[Sentry]
        KMS[AWS KMS / Azure Key Vault]
        INFRA[infracost binary/API]
        OPA[OPA / Conftest]
        DEST[S3 / CloudWatch / SIEM]
        REDIS[(Redis)]
    end

    WEB --> MW
    DESKTOP --> WEB
    MW --> CTRL
    CTRL --> COST --> INFRA
    CTRL --> POLICY --> OPA
    CTRL --> SEC --> KMS
    CTRL --> OWRITE --> OBX
    VALIDATE --> CTRL
    HEALTH --> ORG
    HEALTH --> REDIS
    METRICS --> PROM
    OTEL -. optional .-> OTLP
    SENTRY -. optional .-> SENT
    DRAIN --> OBX
    DRAIN --> DLQ
    DRAIN --> AUDIT --> DEST
    MIGRATE --> MSEC
    CTRL -. SET LOCAL app.current_org .-> ORG
    DRAIN -. SET LOCAL app.current_org .-> ORG
```

### Request/Trace/Org-Context Flow

```mermaid
sequenceDiagram
    participant C as Client
    participant MW as Middleware
    participant DB as PostgreSQL (RLS)
    participant OBX as outbox_messages
    participant W as OutboxDrainBackgroundService
    participant EXT as External Consumer (S3/CW/SIEM)

    C->>MW: HTTP request (JWT with org claim)
    MW->>MW: start Activity (Trace_Id), assign Correlation_Id
    MW->>DB: open connection, SET LOCAL app.current_org = <org>
    MW->>DB: state change + INSERT outbox_messages (same tx)
    DB-->>MW: COMMIT (event persisted iff commit)
    MW->>DB: RESET app.current_org (pooled-connection safety)
    MW-->>C: response (Trace_Id attached)
    loop poll
        W->>OBX: claim pending (ordered per aggregate)
        W->>EXT: deliver (at-least-once)
        alt success
            W->>OBX: mark delivered
        else failure within budget
            W->>OBX: schedule retry (exponential backoff)
        else budget exhausted
            W->>OBX: move to dead_letter_messages
        end
    end
```

## Components and Interfaces

### 1. Observability

Registered in `Program.cs` / Infrastructure DI. Instrumentation is always on; **exporters are conditional on configuration**.

```csharp
// Application/Configuration
public sealed class ObservabilityOptions
{
    public string? OtlpEndpoint { get; init; }          // null => trace/metric export disabled
    public bool MetricsEnabled { get; init; } = true;   // Prometheus endpoint toggle
    public string? SentryDsn { get; init; }             // null => error tracking disabled
    public string ServiceName { get; init; } = "terraform-validation-api";
}

// Infrastructure/Observability
public static class ObservabilityRegistration
{
    // Registers OpenTelemetry tracing + metrics with ASP.NET Core + Npgsql instrumentation.
    // OTLP exporter added only when OtlpEndpoint is set; failure to reach the collector is
    // swallowed by the SDK's batching exporter (degraded, non-fatal).
    public static IServiceCollection AddPlatformObservability(
        this IServiceCollection services, ObservabilityOptions options);
}
```

- **Tracing**: `AddAspNetCoreInstrumentation()` creates a span per inbound request; `Trace_Id` is attached to the response via a header/`HttpContext` item. Background workers wrap each unit of work in `ActivitySource.StartActivity(...)`. Trace context is propagated into outbox records (a `trace_context` column carries W3C `traceparent`) so a drain span links back to the originating request trace.
- **Metrics**: A `Meter` records `http.server.request.count`, `http.server.request.duration`, `http.server.request.errors` (tagged by route), worker `outcome` counters (success/failure), and observable gauges `outbox.pending.count` and `deadletter.count`. Exposed at `/metrics` via the Prometheus exporter when `MetricsEnabled`.
- **Logging**: Serilog JSON formatter with enrichers that pull `Correlation_Id` (from an `HttpContext`/`AsyncLocal` accessor) and `Trace_Id` (from `Activity.Current`). A correlation middleware assigns/propagates `Correlation_Id`; workers reading an outbox record adopt the record's originating `Correlation_Id`.
- **Error tracking**: Sentry registered only when `SentryDsn` is set. A `BeforeSend` hook redacts known secret fields and never transmits `Managed_Secret` plaintext. Send failures are logged locally and do not interrupt the operation.
- **Health**: `/health` returns healthy while the process runs; `/health/ready` aggregates Npgsql + Redis checks and lists each unavailable dependency by name. Neither endpoint emits credentials or secret values.

### 2. Durable Transactional Outbox

```csharp
// Application/Interfaces
public interface IOutboxWriter
{
    // Enlists an outbox row in the CURRENT EF Core transaction/change-tracker. The row is
    // persisted iff the enclosing SaveChanges/transaction commits (atomic with the state change).
    void Enqueue(OutboxMessage message);
}

public interface IOutboxDrainer
{
    // Claims a bounded batch of pending messages, ordered by (aggregate_id, sequence),
    // respecting per-aggregate ordering and NextRetryAt scheduling.
    Task<IReadOnlyList<OutboxMessage>> ClaimPendingAsync(int batchSize, DateTime now, CancellationToken ct);
    Task MarkDeliveredAsync(Guid outboxId, DateTime now, CancellationToken ct);
    // Applies exponential backoff or moves to dead-letter when the retry budget is exhausted.
    Task<bool> ApplyFailureAsync(Guid outboxId, string? error, DateTime now, CancellationToken ct);
}

public interface IOutboxMessageHandler
{
    string EventType { get; }                 // dispatch key
    Task HandleAsync(OutboxMessage message, CancellationToken ct);
}

// Consumers implement idempotency by recording processed event ids.
public interface IProcessedEventStore
{
    Task<bool> TryMarkProcessedAsync(Guid eventId, string consumer, CancellationToken ct); // false if already processed
}
```

**Transactional write pattern** (same transaction as the state change):

```csharp
public async Task ApplyRunResultAsync(Run run, CancellationToken ct)
{
    await using var tx = await _db.Database.BeginTransactionAsync(ct);

    run.Status = RunStatus.Applied;                 // 1. state change
    _db.Runs.Update(run);

    _outbox.Enqueue(OutboxMessage.For(               // 2. event in the SAME change-tracker
        aggregateId: run.WorkspaceId,                //    ordering key
        eventType: "run.applied",
        payload: RunAppliedEvent.From(run),
        correlationId: _correlation.Current,
        traceContext: Activity.Current?.Id));

    await _db.SaveChangesAsync(ct);                  // 3. atomic commit: row exists IFF commit
    await tx.CommitAsync(ct);
}
```

**Worker loop** (`OutboxDrainBackgroundService`, following the existing scoped-polling `BackgroundService` pattern):

```csharp
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    while (!stoppingToken.IsCancellationRequested)
    {
        using var scope = _scopeFactory.CreateScope();
        var drainer   = scope.ServiceProvider.GetRequiredService<IOutboxDrainer>();
        var handlers  = scope.ServiceProvider.GetRequiredService<IEnumerable<IOutboxMessageHandler>>();
        var now       = DateTime.UtcNow;

        var batch = await drainer.ClaimPendingAsync(BatchSize, now, stoppingToken);
        foreach (var msg in batch) // ordered by (aggregate_id, sequence)
        {
            try
            {
                var handler = handlers.Single(h => h.EventType == msg.EventType);
                await handler.HandleAsync(msg, stoppingToken);      // consumer is idempotent
                await drainer.MarkDeliveredAsync(msg.Id, DateTime.UtcNow, stoppingToken);
            }
            catch (Exception ex)
            {
                // exponential backoff, or dead-letter when the budget is exhausted
                await drainer.ApplyFailureAsync(msg.Id, ex.Message, DateTime.UtcNow, stoppingToken);
            }
        }

        await Task.Delay(PollInterval, stoppingToken);
    }
}
```

**Backoff schedule** reuses the existing audit-export semantics: retry `N` is deferred by `2^(N-1)` seconds (1s, 2s, 4s, 8s, 16s) with `MaxRetries = 5`; once `RetryCount > MaxRetries` the row moves to `dead_letter_messages` with the last failure reason. This is the same rule already implemented in `AuditExportBackgroundService.ApplyDeliveryFailure`/`CalculateRetryDelay`, so behavior is consistent across both paths.

**Audit export re-backing**: `IAuditLogger.LogAsync` continues to be the central write path. The audit entry is now written via the outbox (`event_type = "audit.entry"`) within the same transaction as the action being audited. An `AuditExportOutboxHandler` performs the existing S3/CloudWatch/SIEM delivery (reusing `IExportDestination` implementations), so external delivery behavior for all three destinations is preserved while durability improves.

### 3. Tenant Isolation (RLS + Org-Context)

```csharp
// Infrastructure/Data - sets the session GUC that RLS policies read.
public interface IOrgContextAccessor
{
    Guid? CurrentOrg { get; }        // from the authenticated org claim, or worker-assigned
}

// EF Core connection interceptor: on each opened connection, SET LOCAL app.current_org
// from the ambient org context; on return-to-pool, RESET to prevent leakage.
public sealed class OrgContextConnectionInterceptor : DbConnectionInterceptor
{
    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken ct = default)
    {
        var org = _accessor.CurrentOrg;
        await using var cmd = connection.CreateCommand();
        // Parameterized via set_config to avoid injection; is_local = true scopes to the tx/session.
        cmd.CommandText = "SELECT set_config('app.current_org', @org, false)";
        cmd.Parameters.Add(new NpgsqlParameter("org", org?.ToString() ?? string.Empty));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public override void ConnectionReleasing(/* ... */) // RESET app.current_org before pooling
    { /* SELECT set_config('app.current_org', '', false) */ }
}
```

- **API path**: the correlation/org middleware establishes `IOrgContextAccessor.CurrentOrg` from the JWT org claim before database access; the interceptor sets `app.current_org` on the connection and resets it when the connection returns to the pool (Requirement 10.1, 10.2).
- **Background path**: workers that process work on behalf of an organization set the org context explicitly (an `OrgContextScope` helper) before touching org-scoped tables (Requirement 10.3).
- **No-context default**: RLS policies use `current_setting('app.current_org', true)`; when unset/empty, the `USING` predicate matches no rows, so org-scoped queries return nothing (Requirement 10.4).
- **Migration/superuser consideration**: RLS is enabled with `ENABLE ROW LEVEL SECURITY` plus `FORCE ROW LEVEL SECURITY` so the table owner is not implicitly exempt. Schema migrations run under a dedicated migration role that is granted `BYPASSRLS` (or explicitly disables/re-enables policies within the migration) so DDL and data backfills are not blocked; the application's runtime role does **not** have `BYPASSRLS`.

### 4. Secrets: Envelope Encryption

```csharp
// Application/Interfaces
public interface IKmsProvider
{
    string ProviderId { get; }                                  // "aws-kms" | "azure-kv" | "local-dev"
    string CurrentKeyId { get; }                                // KEK identifier + version
    Task<WrappedDek> WrapAsync(byte[] plaintextDek, CancellationToken ct);
    Task<byte[]> UnwrapAsync(WrappedDek wrapped, CancellationToken ct);
    // Re-wrap an existing DEK under the current KEK version without touching secret payloads.
    Task<WrappedDek> RewrapAsync(WrappedDek wrapped, CancellationToken ct);
}

public sealed record WrappedDek(byte[] CipherBlob, string KekKeyId, int KekVersion);

public interface ISecretProtector
{
    // Generates a fresh per-secret DEK, encrypts the plaintext (AES-256-GCM), wraps the DEK.
    Task<ProtectedSecret> ProtectAsync(string plaintext, CancellationToken ct);
    Task<string> UnprotectAsync(ProtectedSecret secret, CancellationToken ct);
    // Rotation: re-wrap the DEK under the current KEK; ciphertext/plaintext unchanged.
    Task<ProtectedSecret> RewrapAsync(ProtectedSecret secret, CancellationToken ct);
}

public sealed record ProtectedSecret(
    byte[] Ciphertext, byte[] Nonce, byte[] AuthTag, WrappedDek WrappedDek);
```

- **Envelope scheme**: `ProtectAsync` creates a random 256-bit DEK, encrypts plaintext with AES-256-GCM, then wraps the DEK via `IKmsProvider.WrapAsync`. Only the ciphertext + wrapped DEK + KEK key id/version are persisted. There is **no** static application-wide key (Requirement 12.3).
- **Providers**: `AwsKmsProvider` (KMS `Encrypt`/`Decrypt` on the DEK), `AzureKeyVaultProvider` (Key Vault `WrapKey`/`UnwrapKey`), `LocalDevKmsProvider` (a locally held KEK for development that still exercises the full wrap/unwrap path).
- **Rotation** (Requirement 13): introduce a new KEK version; `RewrapAsync` unwraps the DEK with its recorded version and re-wraps with the current version. Secret payloads (`Ciphertext`) are never decrypted or rewritten. Reads always decrypt using the KEK version recorded on the row, so multiple versions coexist safely.
- **Migration** (Requirement 14): a `SecretMigrationBackgroundService` (or one-shot command) converts existing AI provider keys, SSO client secrets, and export-destination credentials to `ProtectedSecret`s. It reads legacy values through their existing accessors, protects them, writes the new columns, and marks the row migrated. Individual failures are recorded and skipped; unmigrated rows remain readable via the legacy path until converted. On completion it reports migrated/failed counts. Existing read/use sites are refactored to go through `ISecretProtector.UnprotectAsync`, transparently handling migrated and not-yet-migrated rows.

### 5. Infracost Cost Estimation Engine

```csharp
// Infrastructure/Services - selected by config; implements the EXISTING interface unchanged.
public sealed class InfracostCostEstimator : ICostEstimatorService
{
    public async Task<CostBreakdown> EstimateAsync(Guid runId, string planJson, CancellationToken ct = default)
    {
        if (!_infracost.IsAvailable)                       // binary/API key absent
            return CostBreakdown.Unavailable(runId, "Infracost binary or API key not configured");

        try
        {
            var result = await _infracost.RunBreakdownAsync(planJson, ct); // shell out (or API)
            return MapToCostBreakdown(runId, result);       // -> total/previous/delta/currency/groups
        }
        catch (Exception ex)
        {
            return CostBreakdown.Unavailable(runId, $"Infracost error: {ex.Message}"); // never throws to caller
        }
    }
    // GetHistoryAsync / RefreshPricingCacheAsync / GetCacheStatusAsync delegate to existing storage.
}
```

- Feeds Terraform plan JSON to `infracost breakdown --format json` (or the Infracost Cloud API), maps line items into `ResourceTypeGroup`/`ResourceCostLine`, and populates total/previous/delta monthly cost + currency, preserving the existing `CostBreakdown` contract (Requirement 15.1, 15.2, 15.5).
- When the binary/API key is missing or estimation errors, returns `Status = unavailable` with a reason and **does not fail the run** (Requirement 15.3, 15.4).

### 6. OPA Policy Evaluation Engine

```csharp
public sealed class OpaPolicyEngine : IPolicyEngine
{
    public async Task<PolicyEvaluationResult> EvaluateAsync(
        Guid runId, Guid? workspaceId, Guid organizationId,
        JsonDocument planJson, CostEstimate? costEstimate, CancellationToken ct = default)
    {
        if (!_opa.IsAvailable)
            return PolicyEvaluationResult.Skipped(runId, "OPA engine unavailable"); // never fails the run

        var regoResults = await _opa.EvaluateAsync(planJson, _policyLoader.LoadRego(organizationId), ct);
        return MapToEvaluationResult(regoResults); // -> PolicySeverity + overall status strings
    }
    // DryRunAsync / legacy EvaluateAsync / LoadPoliciesAsync map analogously.
}
```

- Evaluates plan JSON against Rego policies using an embedded OPA/WASM runtime or the `opa`/`conftest` binary. Each result maps to `PolicySeverity` (Advisory, SoftMandatory, HardMandatory) and to the existing overall status strings (`passed`, `advisory_failed`, `soft_mandatory_failed`, `hard_mandatory_failed`), so hard-mandatory failures apply the same enforcement outcome as today (Requirement 16.2, 16.3, 16.5).
- When OPA is unavailable, records the evaluation as `skipped` with a reason and does not fail the run solely due to OPA unavailability (Requirement 16.4).

### 7. Workspace `terraform validate` Diagnostics

```csharp
// GET /api/v1/workspaces/{id}/code/validate
public sealed record ValidateDiagnostic(
    string Uri, string Path, string Severity, string Message, string? Source,
    int Line, int Column,
    int StartLineNumber, int StartColumn, int EndLineNumber, int EndColumn);

public interface ITerraformValidateService
{
    // Runs `terraform validate -json` in the resolved (confined) workspace dir and maps
    // diagnostics to the frontend Diagnostic shape. Returns empty when clean; a typed error
    // result (not malformed diagnostics) when validate cannot run.
    Task<ValidateResult> ValidateAsync(Guid workspaceId, CancellationToken ct);
}
```

- The controller resolves the workspace directory via `IWorkspacePathResolver`, runs `terraform validate -json`, and maps each diagnostic to the exact frontend `Diagnostic` contract (`uri`, `path`, `severity`, `message`, `source?`, `line`, `column`, `startLineNumber`, `startColumn`, `endLineNumber`, `endColumn`). Terraform ranges are 1-based; `line`/`column` alias the range start.
- Empty diagnostics when validate reports no problems (Requirement 19.4); a typed error result identifying the failure when validate cannot run (Requirement 19.5).
- **Frontend wiring** in `IDE.tsx`: fetch validate results and pass them to `<ProblemsPanel extraDiagnostics={validateDiagnostics} />`. `mergeDiagnostics` already unions LSP + extra diagnostics, so no change to `ProblemsPanel` internals is required.

### 8. Terminal Security Hardening

- **Minimal child environment**: the PTY sandbox builds the child process environment from an **allowlist** (e.g., `PATH`, `HOME`, `TERM`, `LANG`, workspace-specific vars) and never inherits the parent process environment wholesale. Platform secret env vars (DB connection strings, KMS credentials, API keys, `Sentry`/export credentials) are excluded by construction (Requirement 20.1).
- **Command allowlist default posture**: only commands on the `Command_Allow_List` execute; anything else is denied by default (Requirement 20.2).
- **Workspace confinement**: file paths referenced by terminal commands are resolved and validated through `IWorkspacePathResolver.TryResolvePath`, reusing the existing traversal guard; paths outside the workspace directory are denied (Requirement 20.3, 20.4).
- **Threat model doc**: a `docs/terminal-threat-model.md` describes the trust boundary (untrusted terminal input vs. trusted host process), the excluded secrets, and the confinement guarantees (Requirement 20.5).

### 9. Desktop Build with Spaces in Path

- Switch the `Desktop_Crate` build to the **MSVC** toolchain (which does not invoke GNU `windres`) via a pinned `rust-toolchain.toml` (`channel = "stable-x86_64-pc-windows-msvc"`) and/or a `tauri.conf.json`/`build.rs` adjustment that avoids the GNU `windres` path-with-spaces failure (Requirement 21.1).
- Document the required desktop build configuration and prerequisites; treat actual build verification as environment-dependent (local toolchain) rather than asserting a guaranteed build (Requirement 21.2, 21.3).

### 10. CI Security & Supply-Chain Workflows

GitHub Actions workflows (pipeline artifacts, not runtime code): **CodeQL** (SAST) on each PR, **dependency scanning** (e.g., `dotnet list package --vulnerable` / `npm audit` / Dependabot), **container image scanning** (Trivy or Grype), **IaC scanning** (tfsec or checkov) against the platform's own infra, and **SBOM** generation (Syft/CycloneDX). Findings at or above the configured severity threshold are reported in pipeline results (Requirement 17).

## Data Models

### New Tables

```sql
-- Transactional outbox (Requirements 6, 7, 8)
CREATE TABLE outbox_messages (
    id              uuid PRIMARY KEY,                    -- stable event id across attempts (6.5)
    aggregate_id    uuid NOT NULL,                       -- ordering key per aggregate (7.2)
    sequence        bigint GENERATED ALWAYS AS IDENTITY, -- monotonic persisted order
    event_type      text NOT NULL,
    payload         jsonb NOT NULL,
    correlation_id  text NULL,                           -- carried to consumer logs (3.4)
    trace_context   text NULL,                           -- W3C traceparent for span linking
    status          text NOT NULL DEFAULT 'pending',     -- pending | delivered
    retry_count     int  NOT NULL DEFAULT 0,
    next_retry_at   timestamptz NULL,                    -- backoff schedule (8.1, 8.2)
    last_error      text NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    delivered_at    timestamptz NULL
);
CREATE INDEX ix_outbox_pending ON outbox_messages (status, next_retry_at, aggregate_id, sequence);

-- Dead-letter store (Requirement 8.3, 8.4)
CREATE TABLE dead_letter_messages (
    id              uuid PRIMARY KEY,                    -- original outbox id
    aggregate_id    uuid NOT NULL,
    event_type      text NOT NULL,
    payload         jsonb NOT NULL,
    correlation_id  text NULL,
    retry_count     int  NOT NULL,
    last_error      text NOT NULL,                       -- last failure reason
    created_at      timestamptz NOT NULL,
    dead_lettered_at timestamptz NOT NULL DEFAULT now()
);

-- Idempotency ledger for consumers (Requirement 7.1)
CREATE TABLE processed_events (
    event_id   uuid   NOT NULL,
    consumer   text   NOT NULL,
    processed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (event_id, consumer)
);
```

### Managed Secret Columns

Added to each table that stores a `Managed_Secret` (`ai_api_keys`, `sso_configurations` secret fields, `export_destinations` credential fields). New columns coexist with the legacy column during migration (Requirement 12.5, 14.2):

```sql
ALTER TABLE ai_api_keys
    ADD COLUMN secret_ciphertext   bytea NULL,
    ADD COLUMN secret_nonce        bytea NULL,
    ADD COLUMN secret_auth_tag     bytea NULL,
    ADD COLUMN dek_wrapped         bytea NULL,   -- wrapped data-encryption key
    ADD COLUMN kek_key_id          text  NULL,   -- KMS key identifier
    ADD COLUMN kek_version         int   NULL,   -- KEK version for rotation (13.2)
    ADD COLUMN secret_migrated     boolean NOT NULL DEFAULT false;
-- Equivalent columns applied to sso_configurations and export_destinations secret fields.
```

### RLS Policy DDL Sketch (Requirement 9)

```sql
-- Applied to every org-scoped table (workspaces, runs, audit_entries, ...)
ALTER TABLE workspaces ENABLE ROW LEVEL SECURITY;
ALTER TABLE workspaces FORCE  ROW LEVEL SECURITY;   -- owner not implicitly exempt

CREATE POLICY workspaces_org_isolation ON workspaces
    USING (organization_id = NULLIF(current_setting('app.current_org', true), '')::uuid)      -- read (9.2, 9.3, 10.4)
    WITH CHECK (organization_id = NULLIF(current_setting('app.current_org', true), '')::uuid); -- insert/update (9.4)
-- When app.current_org is unset/empty, NULLIF -> NULL and the predicate is false: no rows.

-- Runtime role has NO bypass; migration role is granted BYPASSRLS for DDL/backfills.
```

### EF Core Migrations List

1. `AddOutboxMessages` — `outbox_messages` + indexes.
2. `AddDeadLetterMessages` — `dead_letter_messages`.
3. `AddProcessedEvents` — `processed_events` idempotency ledger.
4. `AddManagedSecretColumns` — envelope columns on secret-bearing tables.
5. `EnableRowLevelSecurity` — `ENABLE`/`FORCE RLS` + `CREATE POLICY` per org-scoped table; runs under the migration role.
6. `AddOutboxTraceCorrelationColumns` — `correlation_id`/`trace_context` (if split from #1).

### Configuration Additions

```jsonc
// appsettings.json (all optional; absence => graceful degradation)
"Observability": { "OtlpEndpoint": null, "MetricsEnabled": true, "SentryDsn": null },
"CostEstimation": { "Engine": "infracost", "InfracostApiKey": null, "InfracostBinaryPath": "infracost" },
"Policy":        { "Engine": "opa", "OpaBinaryPath": "opa", "RegoPolicyDir": "./policies" },
"Secrets":       { "KmsProvider": "local-dev", "AwsKmsKeyId": null, "AzureKeyVaultUri": null }
```

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

These properties are universally quantified and intended for property-based testing (FsCheck on the backend, fast-check on the frontend). Pure infrastructure/wiring criteria (telemetry exporter wiring, CI workflows, E2E/load harnesses, desktop toolchain, threat-model docs) are covered by integration/smoke tests in the Testing Strategy rather than by properties.

### Property 1: Outbox transactional atomicity

*For any* operation that pairs a state change with an enqueued outbox event, the `outbox_messages` row is persisted **if and only if** the enclosing transaction commits; a rolled-back transaction leaves no outbox row and no state change.

**Validates: Requirements 6.1, 6.2**

### Property 2: At-least-once delivery with idempotent end-state equivalence

*For any* outbox event delivered one or more times (duplicates included), the final consumer state equals the state produced by delivering the event exactly once, and the event's identifier is stable across all delivery attempts. Once a record is marked delivered it is excluded from subsequent claims during normal operation.

**Validates: Requirements 6.4, 6.5, 7.1, 7.3**

### Property 3: Per-aggregate ordering

*For any* set of outbox messages sharing an `aggregate_id`, the drainer claims and delivers them in strictly ascending order of their persisted `sequence`.

**Validates: Requirements 7.2**

### Property 4: Exponential backoff schedule

*For any* retry number N in 1..MaxRetries, the delay scheduled before that retry equals `2^(N-1)` seconds (1s, 2s, 4s, 8s, 16s), matching the existing audit-exporter semantics, and `next_retry_at` advances by exactly that delay.

**Validates: Requirements 8.1, 8.2**

### Property 5: Dead-letter after retry budget

*For any* outbox message, it is moved to `dead_letter_messages` with its last failure reason recorded **if and only if** its retry count exceeds `MaxRetries`; while attempts remain it stays pending with an updated `next_retry_at`.

**Validates: Requirements 8.3**

### Property 6: Queue-depth gauge equals table count

*For any* state of the outbox and dead-letter tables, the reported pending-count gauge equals the number of rows with status `pending`, and the dead-letter gauge equals the number of rows in `dead_letter_messages`.

**Validates: Requirements 2.4, 8.4**

### Property 7: Audit-export delivery equivalence (model-based)

*For any* audit entry, delivering it through the outbox-backed `AuditExportOutboxHandler` produces the same per-destination calls and payloads (S3, CloudWatch, SIEM) as the legacy `AuditExportBackgroundService` delivery path.

**Validates: Requirements 8.5**

### Property 8: RLS cross-tenant read denial

*For any* two organizations and any set of rows across them, a query executed with `app.current_org = A` — even one that omits an application-level organization filter — returns exactly organization A's rows and no rows belonging to any other organization; when `app.current_org` is unset, an org-scoped query returns zero rows.

**Validates: Requirements 9.2, 9.3, 10.4, 11.1, 11.3**

### Property 9: RLS cross-tenant write denial

*For any* insert or update targeting an org-scoped table whose `organization_id` does not equal the current `app.current_org`, the database rejects the write.

**Validates: Requirements 9.4, 11.2**

### Property 10: Org-context isolation across pooled connections

*For any* interleaving of requests that reuse a pooled database connection, the effective `app.current_org` observed by each request equals that request's own organization, and the value is reset between requests so no request observes a previous request's organization.

**Validates: Requirements 10.1, 10.2**

### Property 11: Envelope encryption round-trip

*For any* plaintext secret, unprotecting the result of protecting it yields the original plaintext (`Unprotect(Protect(x)) == x`), and the persisted representation includes the wrapped DEK, KEK key identifier, and KEK version.

**Validates: Requirements 12.1, 12.4, 12.5**

### Property 12: No static application-wide key

*For any* set of protected secrets, their per-secret data-encryption keys are pairwise distinct; no single fixed key protects more than one secret.

**Validates: Requirements 12.3**

### Property 13: Key-rotation re-wrap preserves plaintext

*For any* protected secret, re-wrapping under a new KEK version preserves the decrypted plaintext and leaves the secret ciphertext bytes unchanged, while the recorded KEK version becomes the current version; decryption always uses the KEK version recorded on the secret.

**Validates: Requirements 13.1, 13.2, 13.3**

### Property 14: Secret migration completeness

*For any* batch of existing legacy secrets with an arbitrary mix of convertible and failing entries, migration converts every convertible secret to an envelope-encrypted form that decrypts back to its original plaintext, records each failure without aborting the batch, leaves not-yet-migrated secrets readable, and reports migrated and failed counts that sum to the total.

**Validates: Requirements 14.1, 14.2, 14.3, 14.4**

### Property 15: Infracost cost mapping arithmetic consistency

*For any* Infracost breakdown result, the mapped `CostBreakdown` satisfies: total monthly cost equals the sum of group monthly costs, delta equals total minus previous, each group partitions its resources by resource type with no resource in two groups, and currency is populated per the existing contract.

**Validates: Requirements 15.1, 15.2**

### Property 16: Infracost graceful-unavailable never fails the run

*For any* condition in which the Infracost binary/API key is absent or estimation raises an error, `EstimateAsync` returns a `CostBreakdown` with status `unavailable` and a non-empty reason, and never propagates an exception to the caller.

**Validates: Requirements 15.3, 15.4**

### Property 17: OPA result mapping and overall-status precedence

*For any* set of Rego policy outcomes, each outcome maps to a valid `PolicySeverity` (Advisory, SoftMandatory, HardMandatory) and the overall status (`passed`, `advisory_failed`, `soft_mandatory_failed`, `hard_mandatory_failed`) is computed by the same precedence rule the existing policy engine applies — in particular any hard-mandatory failure yields the same enforcement outcome as the existing engine.

**Validates: Requirements 16.2, 16.3, 16.5**

### Property 18: OPA graceful-skip never fails the run

*For any* condition in which the OPA engine is unavailable, evaluation returns a `skipped` result with a reason and does not fail the run solely due to OPA unavailability.

**Validates: Requirements 16.4**

### Property 19: Validate diagnostic shape

*For any* `terraform validate -json` output, each mapped diagnostic carries all required fields (`uri`, `path`, `severity`, `message`, optional `source`, `line`, `column`, `startLineNumber`, `startColumn`, `endLineNumber`, `endColumn`) with `line == startLineNumber`, `column == startColumn`, a severity in {`error`,`warning`,`info`,`hint`}, and when validate reports no problems the mapped collection is empty.

**Validates: Requirements 19.2, 19.4**

### Property 20: Validate failure yields a typed error, never malformed diagnostics

*For any* condition in which `terraform validate` cannot run for a workspace, the endpoint returns a typed error result identifying the failure and emits no partial or malformed diagnostic objects.

**Validates: Requirements 19.5**

### Property 21: Terminal secret-env exclusion

*For any* parent process environment, the child environment handed to a spawned terminal process contains only keys from the allowlist and contains none of the platform secret environment variables.

**Validates: Requirements 20.1**

### Property 22: Terminal command allowlist posture

*For any* command string, the sandbox permits execution **if and only if** the command is on the `Command_Allow_List`; all other commands are denied.

**Validates: Requirements 20.2**

### Property 23: Terminal path confinement

*For any* path referenced by a terminal command (relative, absolute, traversal, or mixed-separator), access is permitted **if and only if** the resolved path stays within the workspace directory, reusing `IWorkspacePathResolver.TryResolvePath`.

**Validates: Requirements 20.3, 20.4**

### Property 24: Trace/correlation propagation across the outbox

*For any* originating `Correlation_Id` and trace context stored on an outbox message, the drain worker's log entries adopt the same `Correlation_Id`, and the stored `traceparent` round-trips unchanged so the drain span links to the originating trace.

**Validates: Requirements 1.3, 3.4**

### Property 25: Structured-log correlation and trace enrichment

*For any* request scope, every log entry emitted while handling the request carries the single assigned `Correlation_Id`, and when an `Activity` is present each related entry includes its `Trace_Id` (and omits the field when no trace exists).

**Validates: Requirements 3.2, 3.3**

### Property 26: No secret leakage in outbound/diagnostic surfaces

*For any* payload that embeds known `Managed_Secret` values, the data emitted to the error tracker (after `BeforeSend` scrubbing) and the health/readiness response contain none of those secret plaintexts or connection credentials.

**Validates: Requirements 4.4, 5.4**

### Property 27: Readiness aggregation correctness

*For any* combination of dependency health-check results, the readiness endpoint reports ready **if and only if** every dependency is healthy, and when not-ready it lists exactly the names of the unavailable dependencies.

**Validates: Requirements 5.3**

## Error Handling

### Observability

| Scenario | Handling |
|----------|----------|
| No OTLP endpoint configured | Skip exporter registration; instrumentation stays on; requests unaffected (graceful) |
| OTLP collector unreachable | SDK batch exporter drops/retries internally; degraded-telemetry indicator recorded; request continues |
| Metrics disabled | `/metrics` not mapped; requests continue |
| Sentry DSN absent | Error tracking disabled; operation continues |
| Sentry unreachable | Failed report logged locally; current operation continues |
| Secret in error payload | `BeforeSend` scrubber removes secret fields before transmit |

### Durable Outbox

| Scenario | Handling |
|----------|----------|
| Enclosing transaction rolls back | No outbox row persisted (atomicity) |
| Handler throws on delivery | `ApplyFailureAsync` increments retry, schedules backoff |
| Retry budget exhausted | Move to `dead_letter_messages` with last error; increment dead-letter metric |
| Duplicate delivery | `IProcessedEventStore.TryMarkProcessedAsync` returns false; consumer no-ops (idempotent) |
| Worker crash mid-batch | Uncommitted `MarkDelivered` leaves row pending; redelivered on restart (at-least-once) |
| Unknown event type | Log and dead-letter after budget; do not block other aggregates |

### Tenant Isolation

| Scenario | Handling |
|----------|----------|
| Missing org claim on authenticated request | `app.current_org` empty; org-scoped queries return no rows; request handled without cross-tenant leak |
| Pooled connection reused | Interceptor resets `app.current_org` on release; next request re-sets its own |
| Migration blocked by RLS | Migration role granted `BYPASSRLS`; runtime role is not |
| Cross-tenant write attempt | RLS `WITH CHECK` rejects; surfaced as a database error mapped to 403/404 |

### Secrets

| Scenario | Handling |
|----------|----------|
| KMS unreachable on wrap | Fail the write with a clear error (secret not persisted in plaintext); retry via caller |
| KMS unreachable on unwrap | Return a typed error to the read site; never fall back to plaintext |
| LocalDev provider in production config | Startup warning; still functions for non-production |
| Individual secret migration fails | Record failure, continue batch, count reported at end |
| Read of not-yet-migrated secret | Legacy path used until migrated |

### Engines

| Scenario | Handling |
|----------|----------|
| Infracost binary/API key missing | `CostBreakdown` status `unavailable` + reason; run not failed |
| Infracost execution error | `CostBreakdown` status `unavailable` + reason; run not failed |
| OPA binary/runtime unavailable | Evaluation `skipped` + reason; run not failed |
| Rego evaluation error | Skipped with reason; run not failed solely due to OPA |

### Validate / Terminal / Desktop

| Scenario | Handling |
|----------|----------|
| `terraform validate` cannot run (no binary / init needed) | Typed error result identifying the failure; no malformed diagnostics |
| Validate clean | Empty diagnostics collection |
| Terminal command not on allowlist | Denied with a clear message |
| Terminal path escapes workspace | `TryResolvePath` returns false; access denied |
| Desktop build on GNU toolchain with spaces | Documented failure mode; MSVC toolchain avoids `windres` path issue |

## Testing Strategy

### Dual Testing Approach

This feature uses both property-based tests and example/integration tests for comprehensive coverage, consistent with the platform's existing conventions.

- **Backend property tests**: [FsCheck](https://fscheck.github.io/FsCheck/) with xUnit, minimum **100 iterations** per property. Each test tagged: `Feature: platform-hardening, Property {N}: {title}`.
- **Frontend property tests**: [fast-check](https://github.com/dubzzz/fast-check) with vitest (already used across the code-editor package), minimum **100 runs**. Same tag convention.
- **Integration/smoke tests**: xUnit integration tests (Testcontainers PostgreSQL for RLS/outbox), Playwright E2E, and k6 load scripts.

Properties run as part of the standard `dotnet test` (backend) and `vitest run` (frontend) suites.

### Property Test Mapping

| Property | Component Under Test | Library | Generator Strategy |
|----------|---------------------|---------|--------------------|
| P1 Outbox atomicity | `IOutboxWriter` + EF tx (Testcontainers) | FsCheck | Random operations with random commit/rollback outcomes |
| P2 At-least-once + idempotent | `OutboxDrainer` + `IProcessedEventStore` | FsCheck | Random events with random delivery multiplicities ≥1 |
| P3 Per-aggregate ordering | `IOutboxDrainer.ClaimPendingAsync` | FsCheck | Random messages sharing/differing `aggregate_id` |
| P4 Backoff schedule | `CalculateRetryDelay` (shared with audit exporter) | FsCheck | Random retry numbers 1..MaxRetries |
| P5 Dead-letter transition | `ApplyFailureAsync` | FsCheck | Random failure counts around the budget boundary |
| P6 Queue-depth gauge | outbox/dead-letter gauges | FsCheck | Random table states |
| P7 Audit-export equivalence | `AuditExportOutboxHandler` vs legacy | FsCheck | Random audit entries; mocked destinations |
| P8 RLS read denial | RLS policies (Testcontainers PG) | FsCheck | Random orgs + rows; queries with/without app filter |
| P9 RLS write denial | RLS `WITH CHECK` | FsCheck | Random rows with matching/mismatched org id |
| P10 Org-context isolation | `OrgContextConnectionInterceptor` | FsCheck | Random request interleavings on one pooled connection |
| P11 Envelope round-trip | `SecretProtector` + `LocalDevKmsProvider` | FsCheck | Random plaintext strings/bytes incl. empty/unicode |
| P12 No static key | `SecretProtector` | FsCheck | Random secret sets; assert DEK pairwise distinct |
| P13 Rotation re-wrap | `SecretProtector.RewrapAsync` | FsCheck | Random secrets across KEK versions |
| P14 Migration completeness | `SecretMigrationBackgroundService` | FsCheck | Random batches with random success/failure |
| P15 Infracost mapping | `InfracostCostEstimator` mapper | FsCheck | Random Infracost-shaped results |
| P16 Infracost unavailable | `InfracostCostEstimator` | FsCheck | Random unavailability/error conditions |
| P17 OPA mapping/status | `OpaPolicyEngine` mapper | FsCheck | Random Rego outcome sets incl. hard-mandatory |
| P18 OPA skip | `OpaPolicyEngine` | FsCheck | Random unavailability conditions |
| P19 Diagnostic shape | validate mapper (backend) + merge (frontend) | FsCheck + fast-check | Random validate JSON incl. empty |
| P20 Validate error | `TerraformValidateService` | FsCheck | Random run-failure conditions |
| P21 Terminal env exclusion | PTY env builder | FsCheck | Random parent env maps incl. secret keys |
| P22 Command allowlist | PTY allowlist predicate | FsCheck | Random command strings |
| P23 Path confinement | `IWorkspacePathResolver.TryResolvePath` | FsCheck | Random relative/absolute/traversal paths |
| P24 Outbox propagation | drain logging + trace linking | FsCheck | Random correlation ids + traceparents |
| P25 Log enrichment | Serilog enrichers | FsCheck | Random request scopes with/without Activity |
| P26 No secret leakage | Sentry `BeforeSend` + health serializer | FsCheck | Random payloads embedding secret values |
| P27 Readiness aggregation | readiness aggregator | FsCheck | Random dependency health combinations |

### Example / Unit Tests

- Metrics endpoint returns Prometheus text format; disabled config unmaps it.
- Health endpoint healthy while running; readiness example with all deps up.
- Structured log entry is valid JSON with expected fields.
- KMS provider selection (AwsKms/AzureKeyVault/LocalDev) resolves correctly.
- `CostBreakdown` record shape unchanged (contract snapshot).
- Background worker sets org context before org-scoped access.
- `IDE.tsx` passes validate results into `ProblemsPanel.extraDiagnostics`; `mergeDiagnostics` unions them.

### Integration Tests (1–3 examples each)

- OpenTelemetry: span produced per request; Trace_Id on response; unreachable OTLP endpoint does not fail requests.
- Sentry: unhandled exception captured with Correlation_Id/Trace_Id; unreachable DSN records locally and continues.
- Readiness with Postgres/Redis up and down (Testcontainers).
- Outbox restart resumes pending delivery (Testcontainers PostgreSQL).
- RLS smoke: every org-scoped table has RLS enabled with a policy present (Requirement 9.1).
- OPA evaluation of a representative plan against sample Rego policies.

### Smoke Tests

- CI workflows present and valid; required jobs (CodeQL, dependency scan, container scan, tfsec/checkov, SBOM) run and report threshold findings (Requirement 17).
- Playwright E2E specs exist for login, workspace creation, run trigger, and editor, and report pass/fail (Requirement 18.1, 18.2).
- k6 scripts exist for key endpoints and emit throughput/latency/error-rate (Requirement 18.3, 18.4).
- Terminal threat-model doc present with trust boundary, excluded secrets, and confinement guarantees (Requirement 20.5).
- Desktop `rust-toolchain.toml`/`tauri.conf.json` change present; build prerequisites documented; verification treated as environment-dependent (Requirement 21).

### Test Project Structure

```
tests/
├── TerraformValidation.Tests.Unit/
│   ├── Observability/  Outbox/  Secrets/  Engines/  Validate/  Terminal/
├── TerraformValidation.Tests.Property/
│   ├── OutboxAtomicityProperties.cs        (P1)
│   ├── OutboxDeliveryProperties.cs         (P2, P3)
│   ├── BackoffAndDeadLetterProperties.cs   (P4, P5, P6)
│   ├── AuditExportEquivalenceProperties.cs (P7)
│   ├── RlsIsolationProperties.cs           (P8, P9, P10)
│   ├── EnvelopeEncryptionProperties.cs     (P11, P12, P13)
│   ├── SecretMigrationProperties.cs        (P14)
│   ├── InfracostMappingProperties.cs       (P15, P16)
│   ├── OpaMappingProperties.cs             (P17, P18)
│   ├── ValidateDiagnosticProperties.cs     (P19, P20)
│   ├── TerminalSandboxProperties.cs        (P21, P22, P23)
│   └── ObservabilityPropagationProperties.cs (P24, P25, P26, P27)
├── TerraformValidation.Tests.Integration/
│   ├── OutboxRestartTests.cs  RlsSmokeTests.cs  ReadinessTests.cs  OpaEvaluationTests.cs
│   └── ObservabilityTests.cs
packages/frontend/src/components/workspace/code-editor/
│   └── validateDiagnostics.property.test.ts  (P19 frontend merge)
e2e/                # Playwright specs: login, workspace-create, run-trigger, editor
load/               # k6 scripts for key endpoints
```

---

Design complete. This document covers Overview, Architecture (with diagrams), Components and Interfaces (concrete C# sketches for `IKmsProvider`, `IOutboxWriter`/`IOutboxDrainer`, `ISecretProtector`, `InfracostCostEstimator`, `OpaPolicyEngine`, and the org-context interceptor), Data Models (outbox/dead-letter/managed-secret schemas, RLS DDL, migrations list), 27 universally-quantified Correctness Properties mapped to requirements, Error Handling, and a dual Testing Strategy (FsCheck + fast-check + Playwright + k6). Graceful degradation is emphasized throughout.
