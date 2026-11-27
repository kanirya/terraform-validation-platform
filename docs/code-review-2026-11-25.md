# Code Review: Terraform Validation & Simulation Platform

Date: 2026-11-25. Scope: backend (`src/`), frontend (`packages/frontend`), desktop build, deployment (`deploy/`), tests. No source files were changed.

## 1. What was run

| Check | Result |
|---|---|
| `dotnet build TerraformValidation.slnx` | Succeeds. 0 errors, 112 warnings (mostly NuGet vulnerability and assembly-version warnings, see M12) |
| `dotnet test TerraformValidation.slnx` | 842 of 843 pass. The one failure (`CrossTenantAccessIntegrationTests`) is order-dependent and passes when run alone (see L6) |
| Frontend `tsc -b` | Passes |
| Frontend `vitest` | 175 of 177 pass. The 2 failures (`lspClient.test.ts`) were timeouts while the backend was building; the file passes 15/15 when run alone |
| Desktop `cargo check` | Could not run: this PC has no MSVC Build Tools (`link.exe` not found). Environment problem, not a code finding |
| Docker runner experiment | `hashicorp/terraform:1.9.8` started the way `DockerManager` starts it exits after about 1 second with code 127, and `docker exec` then fails with "container is not running" (see C1) |
| Tool availability | `tflint`, `checkov`, `infracost` and `opa` are not installed on this PC (relevant to H2) |

Severity key: **Critical** = a core feature does not work or there is a serious security hole; **High** = wrong results or data loss; **Medium** = real bug with limited impact or a missing requirement; **Low** = minor or cleanup.

---

## 2. Critical

### C1. The Docker runner cannot execute anything, and it is the only engine allowed in production

`Program.cs` forbids `LocalExecutionEngine` outside Development, so production must use `ExecutionEngine` + `DockerManager`. That path is broken in four ways:

1. `DockerManager.cs:21-47` creates the container with the image's default entrypoint (`/bin/terraform`) and no command. The container exits immediately, so every `docker exec` fails. Verified by experiment (Section 1). The container needs a long-running command such as `sleep infinity`, or one container per command.
2. `ExecutionEngine.cs:205` returns the success result without `PlanJson`. The orchestrator then analyses `"{}"`, so plan analysis, risk classification and policy checks see zero resources and every run passes.
3. Workspace variables and variable sets are never injected, so any configuration with required variables fails with `-input=false`.
4. The image is never pulled. `CreateContainerAsync` fails with "No such image" on a clean host.

### C2. The production deployment cannot start

- `deploy/docker-compose.prod.yml` sets `ASPNETCORE_ENVIRONMENT=Production` but provides no `Jwt__Secret`, so `Program.cs:108` throws at startup. The deploy guide only mentions `DB_PASSWORD` and `OPENAI_API_KEY`.
- No code calls `Database.Migrate()`. Local mode uses `EnsureCreated()` (`Program.cs:603`) and cloud mode does nothing, so a production database has no tables.
- The whole `Platform` section (environments, feature flags, `AllowedRoots`) exists only in `appsettings.Development.json`. Production has no environments configured.
- The API container has no Docker socket or Docker CLI, so even a fixed Docker runner could not start containers. The `terraform-exec` network is declared but never used by runner containers.

### C3. Runs are not isolated between organizations (cloud mode)

- `Run` has no organization column, `runs` is not in the row-level-security table list, and `RunRepository.ListAsync` (`RunRepository.cs:26`) filters only by environment, status, user and date. `GET /api/v1/runs` returns every organization's runs, including `PlanJson`, execution logs and apply output.
- `GET /api/v1/runs/{id}` has no workspace or organization check.
- `WorkspacePermissionAttribute.cs:40` lets any user with the `admin` role skip workspace checks, without checking which organization they are admin of.
- `POST /api/v1/auth/organizations` is anonymous and makes the caller `admin` of the new organization.

Together, anyone who signs up can list other tenants' runs and call `apply` or `destroy` on them. Local single-user mode is not affected.

### C4. "Apply is blocked against real AWS" is not true

The specification (Requirements 2.7, 3.5, 3.6) and the proposal both say plan-only mode blocks `terraform apply` against real AWS. In practice:

- `POST /api/v1/runs/{id}/apply` (`RunsController.cs:203`, command at line 356) runs `terraform apply tfplan` with the workspace's own AWS credentials, whatever the run's execution mode. No security alert is written to the audit log.
- `POST /api/v1/runs/destroy` (line 717) runs `terraform destroy -auto-approve` directly.
- A run planned against LocalStack is applied without the LocalStack endpoint, so it goes to real AWS.
- `tfplan` is stored once per workspace (`%TEMP%\tf-platform-workspaces\{workspaceId}`), not per run. Applying an older run applies whichever plan was written last, which may be a plan the user never reviewed.

### C5. Secrets are exposed in API responses and logs

- Nothing reads `before_sensitive` / `after_sensitive`. `terraform show -json` contains sensitive attribute values in plain text, and they are returned by `GET /runs/{id}` (raw `PlanJson`) and by the report's `before`/`after` fields (`RunsController.cs:108`). This breaks Requirements 11.3 and 22.2.
- `LocalExecutionEngine.cs:163` writes every variable not marked sensitive into the run log, including values such as `AWS_ACCESS_KEY_ID` if the user did not tick "sensitive". Terraform stdout and stderr are stored unfiltered.
- `SanitizeHelper.Sanitize` exists but nothing calls it.

---

## 3. High

### H1. Reports are never saved, and the report endpoint invents data

- `IReportRepository` is registered but never injected. `PipelineOrchestrator.cs:489` generates a report and discards it, and the failure-path reports are discarded too.
- The report input passes `null` for policy results (`PipelineOrchestrator.cs:488`), so the report's policy section is always empty.
- `GET /runs/{id}/report` rebuilds a report on each request and hard-codes `staticAnalysis = { clean = true, hasCriticalFindings = false }` and `policyViolations = []`. Real static-analysis findings are never shown.

### H2. Static analysis reports "clean" when it did not run

`StaticAnalyzer.cs`:

- The arguments are built by string interpolation without quotes (lines 31 and 93). Any path with a space breaks them, including this project's own folder (`C:\Creative Work\TF AWS semulation`).
- If `tflint` or `checkov` is missing, the exception is swallowed and the result counts as clean (line 19). On this PC neither tool is installed, so every run reports a clean scan.
- Open-source Checkov does not return a severity, so `DetermineCheckovSeverity` returns `"medium"` (line 173). The "halt on high-severity findings" rule (Requirement 7.5) therefore never triggers. This is likely but not tested here, because Checkov is not installed.
- Non-JSON output throws an unhandled `JsonException`, and processes are not killed on cancellation.

### H3. Runs are never linked to their workspace

`StartRunAsync` never copies `request.WorkspaceId` onto `Run.WorkspaceId`; only promotions set it. As a result:

- Workspace cost summaries are always empty (`CostEstimateRepository` filters by `Run.WorkspaceId`).
- `EnvironmentCleanupService.cs:157` finds no runs, so development workspaces are **archived N days after creation even if they are in daily use**.
- Promotion records get `SourceWorkspaceId = Guid.Empty`.
- Permission checks find the workspace by directory path (`WorkspacePermissionAttribute.cs:134`). When two workspaces share a path, the check can run against the wrong workspace.

### H4. Variable sets have no effect on runs

`PipelineOrchestrator.cs:313` merges variable sets, but the result is only logged. It is never passed to the execution engine, which reads workspace variables directly from the database.

### H5. AWS credentials are shared between runs through one temp file

`LocalExecutionEngine.cs:446` and the apply path in `RunsController` both write `%TEMP%\tf-platform-empty-aws\credentials`. A plan (queue worker) and an apply (controller background task) can run at the same time and overwrite or delete each other's credentials, so a run can use another workspace's AWS account. The apply path never deletes the file, so the secret key stays on disk.

### H6. The engine edits the user's own Terraform files

To remove a `cloud {}` block, `LocalExecutionEngine.cs:219` rewrites the `.tf` file in place and restores it afterwards. When the run has no workspace ID, and in the apply path, this is the user's real file. If the process is killed mid-run, the file is left modified. The detection is a plain `Contains("cloud {")`, so it also matches comments and strings, and the brace counter ignores braces inside strings.

### H7. Local-apply mode never applies

`LocalExecutionEngine` (the engine used whenever LocalStack is enabled) has no `apply` stage (stages end at line 272). The planned `_platform_override.tf` provider override is never created. Requirement 4.3 is not implemented, and this is the "local simulation" half of the proposal.

---

## 4. Medium

- **M1. Concurrency limits are not enforced.** `QueueManager.AcquireSlotAsync` / `ReleaseSlotAsync` are never called. There is one queue worker, so plans run one at a time across all environments. `RPOP` (`QueueConsumerWorker.cs:52`) loses a job if the process stops mid-run, leaving the run stuck in Running. Production Redis uses `allkeys-lru`, which can evict the queue and lock keys.
- **M2. Apply and destroy run as fire-and-forget tasks.** On the 10-minute timeout (`RunsController.cs:382`) the Terraform process is not killed, but the workspace is unlocked while it keeps running. The lock is check-then-set without a concurrency token, so two requests can both apply. After a restart, runs stay "running" forever.
- **M3. The isolated workspace copy goes stale.** Files deleted from the source are never removed from the copy, so they keep appearing in plans. The "keep newer state" logic does nothing because the earlier copy loop already overwrote the state file. Output is capped at 5 MB but reading then stops, so a large `show -json` blocks Terraform until timeout.
- **M4. Cancel does nothing in local mode.** `LocalExecutionEngine.cs:415` returns immediately without stopping the process.
- **M5. High-risk changes do not fail a run.** Requirement 12.4 says CI must get a fail status for high-risk changes; only policy results affect the final status.
- **M6. Run creation trusts the client.** `InitiatedBy` comes from the request body (`PipelineOrchestrator.cs:119`), so audit entries can be spoofed. `CreateRun` accepts any host directory as `SourceRef.Repository` and has no workspace "plan" permission check. With the Docker engine this would bind-mount any host path read-write.
- **M7. Row-level security gaps.** Workspaces with a NULL organization are visible to every tenant (`EnableRowLevelSecurity.cs:69`). The production compose file connects as the Postgres image's default user, which is a superuser and bypasses RLS. Local mode uses `EnsureCreated`, which does not create the policies.
- **M8. Destroy output is readable by any viewer.** `GET /runs/destroy-status/{workspaceId}` (line 638) only requires the viewer role and has no workspace check.
- **M9. Folder confinement uses a plain prefix match.** `FilesystemBrowser.cs:91` checks `StartsWith` without a separator, so the root `C:\Users\KamranAli\source` also allows `C:\Users\KamranAli\source-old`.
- **M10. Git tokens are stored on disk.** `GitCloneService.cs:39,49` puts the personal access token into the remote URL, so it is saved in plain text in `.git/config`.
- **M11. No general API rate limiting.** The Redis per-user/per-IP `IRateLimiter` (Requirement 26) is registered but never used. Only the auth and AI endpoints are limited.
- **M12. Vulnerable packages** (from the build output): `Microsoft.OpenApi` 2.0.0 (high), `System.Security.Cryptography.Pkcs` and `.Xml` 10.0.7 (high), `Aspire.Hosting` 13.2.2 (high), `Aspire.Dashboard.Sdk` 13.2.2 (critical), `MessagePack` 2.5.192 and `System.Formats.Cbor` 9.0.5 (moderate).

## 5. Low

- **L1.** `AiChatPanel.tsx` renders chat text with `dangerouslySetInnerHTML` and a hand-written Markdown converter that does not escape HTML and allows `javascript:` links. The component is not used anywhere; delete it or switch it to the safe `MarkdownMessage`.
- **L2.** `PlanAnalyzer.cs:101` counts a replace as a destroy only. Terraform counts it as one add and one destroy, so the summary numbers differ from Terraform's.
- **L3.** Nginx publishes port 443 with no TLS server block. Security headers are dropped for static files (a location-level `add_header` replaces the server-level ones). `Connection: upgrade` is sent on every API request.
- **L4.** The webhook SSRF check reads IPv6 addresses as if they were IPv4 bytes. It checks DNS once and then connects, which leaves room for DNS rebinding.
- **L5.** `appsettings.Development.json` hard-codes `C:\Users\KamranAli\...` folders in `AllowedRoots`, so a fresh install on another PC cannot browse folders. `SETUP_ON_NEW_PC.md` does not mention it.
- **L6. Flaky tests.** `CrossTenantAccessIntegrationTests` counts NULL-organization rows left by other tests (they are visible by design, see M7). `lspClient.test.ts` uses 5-second waits that time out on a busy machine.
- **L7. Specs are out of date.** The specs say .NET 8, but the code targets .NET 10. Several task lists (for example `notifications-webhooks` at 1 of 71) do not match code that exists.

## 6. Not reviewed

SAML/OIDC validation details, AI model providers, module registry, Visual Infra Studio / collaboration backend, policy-rule and cost-estimator logic, Tauri desktop code, and most frontend pages beyond the security checks above.

## 7. Suggested order of work

1. For the university project (local mode): C4, C5, H1, H2, H3, H7, then H4 to H6. The proposal's core claims (apply blocked, local apply, static-analysis halt, unified report) depend on these.
2. Before any hosted deployment: C1, C2, C3, M1, M2, M7.
3. Then the remaining Medium and Low items, and the package upgrades (M12).

---

## 8. Fix status (2026-11-27)

All changes are in the git repository created for this work (baseline commit `18c5268`, fixes in the commit after it).
"Verified" means checked by an automated test or by the end-to-end run described in Section 10.

| ID | Status | What changed |
|---|---|---|
| C1 | Fixed, verified | Runner containers stay alive (keep-alive entrypoint), the image is pulled when missing, the plan JSON is returned, run variables reach Terraform, and the container is removed afterwards. `DockerRunnerIntegrationTests` runs a real plan in `hashicorp/terraform:1.9.8`. |
| C2 | Fixed, partly verified | `JWT_SECRET`, Docker socket and a shared work folder in `docker-compose.prod.yml`; `setup.sh` generates secrets; cloud mode applies migrations at startup (verified: 79 tables, 9 migrations, 34 RLS policies). The Terraform environments must still be supplied by the operator (documented in `deploy/README.md`). The production stack itself was not deployed. |
| C3 | Fixed, verified | All run endpoints, run search, destroy-status and the AI endpoints check access to the run's workspace; the global `admin` role no longer bypasses workspace checks. Verified with two sign-ups: tenant B gets 0 runs and 404/403 on every tenant-A run and workspace action. Runs still have no organization column, so isolation for runs is enforced by the API, not by row-level security. |
| C4 | Fixed, verified | Apply and destroy of real AWS are refused unless `Platform:FeatureFlags:AllowRealAwsApply` is true, and each refusal is audited as `security_alert.apply_blocked`. Plans are saved per run (`tfplan-{runId}`): applying an older run applies that run's plan, and a stale plan is rejected by Terraform. Local-apply runs can no longer be applied to real AWS. |
| C5 | Fixed, verified | Sensitive values in plan JSON are masked before storage (`PlanSensitiveValueMasker`); log lines name variables but never print values; all output is scrubbed of known secrets and AWS key patterns. Terraform's own state file still contains secrets, as it always does. |
| H1 | Fixed, verified | Reports are stored per run, including real static-analysis results, policy violations and a `ciGate` (pass/fail with reasons). |
| H2 | Fixed, partly verified | Arguments are passed safely (paths with spaces work); a missing or failing tool is a notice and the scan is never "clean"; Checkov checks listed in `Platform:StaticAnalysis:CriticalCheckIds` halt the run. Not tested with real TFLint/Checkov output because neither is installed on this PC. |
| H3 | Fixed, verified | Runs store their workspace id; existing runs are linked at startup when the directory match is unambiguous. |
| H4 | Fixed, verified | Merged variables (variable sets, workspace variables, environment overrides) are passed to the engines, apply, destroy and the AI agent. Overrides are no longer written back into the base variable. |
| H5 | Fixed, verified | Each Terraform invocation gets its own AWS config folder, deleted afterwards. |
| H6 | Fixed, verified | Terraform runs in a private working copy; the user's files are never modified (state is copied back after a successful apply). |
| H7 | Fixed, verified | Local-apply writes a LocalStack provider override in the working copy and applies automatically. Verified: the apply of all 7 planned resources succeeded, and the S3 bucket, SQS queue, DynamoDB table and IAM role were confirmed by listing them in LocalStack. |
| M1 | Fixed | Concurrency slots are acquired and released per run; blocked jobs return to the head of the queue; Redis uses `noeviction` and persistence. Runs lost from the queue are marked failed by the recovery service after 2 hours (the queue is still not crash-safe). |
| M2 | Fixed, verified | Apply status and the workspace lock are claimed atomically (two simultaneous applies: 200 and 409); the process is killed on timeout and the lock is released only after it exits; interrupted applies are marked failed after a restart. |
| M3 | Fixed, verified | The working copy mirrors the source, including deletions; output is drained to the end so large plans cannot block Terraform. |
| M4 | Fixed | Cancelling a run kills its Terraform processes. |
| M5 | Fixed | `ciGate` fails on high-risk changes (`Platform:Execution:FailCiGateOnHighRisk`); the GitHub and GitLab templates use it and treat `PolicyFailed` as final. |
| M6 | Fixed, verified | `InitiatedBy` comes from the signed-in identity; runs need a workspace in cloud mode and an allowed folder in local mode. |
| M7 | Partly fixed | Production can connect as a non-superuser role (`DB_APP_USER=platform_app`, opt-in). NULL-organization workspaces remain visible to all tenants by design of the existing migration; local mode still uses `EnsureCreated`. |
| M8 | Fixed, verified | Destroy status requires access to the workspace. |
| M9 | Fixed, verified | Folder checks require an exact match or a path separator after the root. |
| M10 | Fixed, verified | Git tokens are sent as an HTTP header through environment configuration; remote URLs no longer contain them, and older clones are cleaned on the next pull. |
| M11 | Fixed | A per-user (or per-IP) limit applies to the whole API in cloud mode. It uses the ASP.NET Core limiter, not the unused Redis limiter, so limits are per API instance. |
| M12 | Fixed, verified | `dotnet list package --vulnerable` reports no vulnerable packages. |
| L1 | Fixed | The unused chat panel escapes HTML and allows only http(s) links. |
| L2 | Fixed | A replace counts as one add and one destroy, as in Terraform's summary. |
| L3 | Fixed | Nginx no longer publishes 443 without TLS, keeps security headers on static files and only sends `Connection: upgrade` for WebSockets. |
| L4 | Partly fixed | IPv6, mapped, carrier-grade-NAT and metadata addresses are refused. DNS rebinding between the check and the connection is still possible. |
| L5 | Documented | `SETUP_ON_NEW_PC.md` explains how to change `AllowedRoots`; the checked-in paths are unchanged. |
| L6 | Fixed, verified | The cross-tenant test counts only organization-owned rows; the LSP tests use realistic timeouts. |
| L7 | Not changed | The specification documents still say .NET 8. |

## 9. AI agent review and fixes

The AI agent (`AiService`, `AiController`, `AwsResourceScanner`) had these problems in addition to the
items above. All are fixed; A1 to A5 are covered by `AiAgentTests` with a fake AI provider.

| ID | Problem | Fix |
|---|---|---|
| A1 | The full Terraform state (database passwords, private keys, access keys) and tfvars files were sent to OpenAI/Anthropic. | `AiContextRedactor` removes `sensitive_attributes`, secret-named attributes, sensitive outputs and provider-private data; every prompt is scrubbed and size-bounded. |
| A2 | Edits were made in the platform's private working copy, which every run overwrote, so fixes were lost. Commands ran there without credentials or `init`. | Edits are applied to the workspace's own directory, with a backup in `.tfvp-agent-backups/`. Commands run in the working copy with the workspace's credentials, after `init` when needed. |
| A3 | An edit without `before` text overwrote the whole file with a snippet, deleting the rest. | Existing files change only by exact, unique replacement; new files may be created. |
| A4 | The agent could add `local-exec`/`remote-exec` provisioners or external data sources, which run programs on the server at the next plan. | Such edits are refused; only Terraform files inside the workspace can be edited (no hidden or platform files, no `..`). |
| A5 | The command allow-list could be bypassed with flags such as `-chdir`, `-state-out` or `-var-file=../..`; commands could wait for input forever. | Commands are tokenised and passed without a shell; only listed subcommands and flags are accepted; `-input=false` and timeouts are enforced; `import` keeps the user's state file in step. |
| A6 | No workspace permission checks on AI endpoints; invalid ids crashed with 500. | Reading and scanning need "plan", changing files or state needs "apply"; ids are validated. The multi-model chat checks workspace access too. |
| A7 | Live scans used the server's default credentials and region, not the workspace's account; lists were not paginated; errors were hidden behind an empty "success". | Scans use the workspace's credentials and region (or LocalStack with `target: "localstack"`), paginate every list call and report errors with a `partial`/`error` status. Separate `aws_s3_bucket_versioning` resources are read, so versioned buckets are not reported as drifted. |
| A8 | The wildcard-trust-policy check searched the URL-encoded policy text and never matched. | The policy is decoded and parsed. |
| A9 | Any operator could change the AI provider and API keys for everyone. | `PUT /api/v1/ai/config` is admin-only and validates its input. |
| A10 | Agent history grew without limit and was not thread-safe; a failed AI call reported the infrastructure as "healthy". | History is capped at 50 per workspace and locked; failures report `unknown`. |

Verified end to end against LocalStack: after a local apply the drift scan reported 3 matched resources;
after deleting the DynamoDB table, suspending bucket versioning and creating an extra bucket outside
Terraform, it reported the table as missing, the bucket versioning as drifted (`true -> false`) and the
extra bucket as not in state.

## 10. How the fixes were verified

- Backend: 903 tests pass (6 projects), including 60 new unit tests in `tests/TerraformValidation.UnitTests/CodeReviewFixes/` and 1 new Docker runner integration test.
- Frontend: type check passes, 177 tests pass, production build succeeds.
- End to end: the API was run against throwaway PostgreSQL, Redis and LocalStack containers (removed afterwards) in local mode and in cloud mode, covering local apply, blocked and allowed applies, per-run plans, simultaneous applies, recovery after a restart, drift scans and two-tenant isolation.
- Not verified: real AWS accounts, real TFLint/Checkov output, the production Docker Compose stack, SSO, and the desktop app build (this PC has no MSVC Build Tools).
