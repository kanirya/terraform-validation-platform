# k6 load tests

Load scripts for the Terraform Validation Platform API. Each script targets key endpoints and
reports **throughput**, **latency percentiles**, and **error rate** (Requirements 18.3, 18.4).

## Prerequisites

- [k6](https://k6.io/docs/get-started/installation/) on the PATH (`k6 version`)
- A reachable API instance (`BASE_URL`)
- Credentials: either a pre-issued bearer token (`TOKEN`) or `USER_EMAIL` + `USER_PASSWORD`

No npm install is needed. The scripts import only k6 built-ins and the local `lib/` helpers, so
they run in air-gapped CI.

## Scripts

| Script | Profile | Endpoints exercised |
| --- | --- | --- |
| `smoke.js` | 1 VU, 1 iteration | `/healthz`, `/api/v1/health`, dashboard, workspaces list/detail, workspace runs, runs list, environments |
| `api-read.js` | VU ramp (ramp-up → steady → ramp-down) | dashboard, workspaces list/detail, runs list/detail, environments, health |
| `run-trigger.js` | constant arrival rate | `POST /api/v1/workspaces/{id}/runs`, workspace runs list, run detail |
| `workspace-lifecycle.js` | VU ramp | `POST/GET/DELETE /api/v1/workspaces` (create → read → list → delete) |

`run-trigger.js` and `workspace-lifecycle.js` write to the target (real workspaces, real queued
runs). Point them at a non-production instance.

## Running

```bash
# fast wiring / availability check
k6 run load/smoke.js -e BASE_URL=http://localhost:5000 -e TOKEN=$TOKEN

# read-path load: 25 VUs, 3 minute steady state
k6 run load/api-read.js -e BASE_URL=http://localhost:5000 -e TOKEN=$TOKEN -e VUS=25 -e STEADY=3m

# run pipeline: 3 runs/s for one minute against an existing workspace
k6 run load/run-trigger.js -e BASE_URL=http://localhost:5000 -e TOKEN=$TOKEN \
  -e WORKSPACE_ID=<guid> -e RATE=3 -e ARRIVAL_DURATION=1m

# write path: workspace create/read/delete under 5 VUs
k6 run load/workspace-lifecycle.js -e BASE_URL=http://localhost:5000 -e TOKEN=$TOKEN \
  -e VUS=5 -e TF_DIR=test-terraform -e TFVARS_FILE=test-terraform/terraform.tfvars.json
```

On Windows PowerShell use `$env:TOKEN` in place of `$TOKEN`.

Logging in instead of passing a token:

```bash
k6 run load/api-read.js -e BASE_URL=http://localhost:5000 \
  -e USER_EMAIL=loadtest@example.com -e USER_PASSWORD='...' -e TOTP_CODE=123456
```

Login happens once in `setup()`, so the auth rate limiter is not hit by every VU. If the account
has MFA enabled, supply `TOTP_CODE` or pass a pre-issued `TOKEN`.

k6 exits non-zero when a threshold fails, so any of these commands works as a CI gate.

## Environment variables

| Variable | Default | Purpose |
| --- | --- | --- |
| `BASE_URL` | `http://localhost:5000` | API base URL (trailing slashes trimmed) |
| `TOKEN` / `AUTH_TOKEN` | — | Bearer token; skips the login call |
| `CSRF_TOKEN` | — | Sent as `X-CSRF-Token` when supplied |
| `ORG_ID` | — | Sent as `X-Organization-Id` |
| `USER_EMAIL`, `USER_PASSWORD`, `TOTP_CODE` | — | Credentials used when `TOKEN` is absent |
| `VUS`, `RAMP_UP`, `STEADY`, `RAMP_DOWN` | `10`, `30s`, `1m`, `20s` | VU ramp profile |
| `RATE`, `ARRIVAL_DURATION` | `5`, `1m` | Arrival-rate profile (`run-trigger.js`) |
| `THINK_TIME` | `1` | Seconds of sleep per iteration |
| `WORKSPACE_ID` | — | Existing workspace targeted by `run-trigger.js` |
| `TF_DIR`, `TFVARS_FILE`, `ENVIRONMENT_NAME` | `test-terraform`, `test-terraform/terraform.tfvars.json`, `dev` | Workspace inputs for `workspace-lifecycle.js` (must exist on the API host) |
| `P95_MS`, `P99_MS`, `ERROR_RATE` | `1000`, `2500`, `0.05` | Threshold budget |
| `RESULTS_DIR` | `load/results` | Where the JSON summary artifact is written |
| `INSECURE_SKIP_TLS` | `false` | Skip TLS verification (self-signed staging certs) |

## Metrics and how they map to Requirement 18.4

`lib/metrics.js` records custom metrics on every request, tagged with a logical `endpoint` name:

| Metric | Type | Reports |
| --- | --- | --- |
| `api_requests_total` | Counter | **Throughput** — total requests and per-second rate |
| `api_latency_ms` | Trend | **Latency** — avg / med / p95 / p99 / max |
| `api_error_rate` | Rate | **Error rate** — fraction of unexpected-status responses |
| `api_errors_total` | Counter | Error count |
| `api_payload_bytes` | Trend | Response size, for payload-driven latency regressions |

k6 built-ins (`http_reqs`, `http_req_duration`, `http_req_failed`, `iterations`, `checks`) are
reported alongside them.

Thresholds come from `lib/config.js` (`baseThresholds`): aggregate error rate, p95/p99 latency,
`http_req_failed`, and check pass rate. Each script adds tag-scoped thresholds such as
`api_latency_ms{endpoint:list_workspaces}`, which both enforces the budget per endpoint and makes
that endpoint appear as its own line in the report.

`lib/summary.js` implements `handleSummary`, so every run ends with:

1. A stdout report: duration, request count, throughput (req/s), error count, error rate, latency
   percentiles, a per-endpoint table, and `thresholds PASS/FAIL`.
2. A JSON artifact at `<RESULTS_DIR>/<scenario>-summary.json` containing the full metric set and
   the list of threshold failures, for CI to archive or trend.

Example stdout tail:

```
k6 load test report: api-read
============================================================
duration            110.42 s
requests            4820
throughput          43.65 req/s
errors              3
error rate          0.06 % (3 of 4820 failed)
latency ms          avg 62.31  med 48.00  p95 141.20  p99 268.90  max 512.40

per-endpoint (tag-scoped sub-metrics)
endpoint                                      reqs    p95 ms    p99 ms   err %
------------------------------------------------------------------------------
dashboard                                      964     158.4     281.0    0.00
get_run                                        964      96.2     170.5    0.10
list_workspaces                                964     121.7     205.3    0.00

thresholds          PASS
```

## Layout

```
load/
  lib/config.js    env-var config, threshold budget, VU/arrival-rate profiles
  lib/client.js    auth (setup-time login), authenticated request helper, JSON/envelope helpers
  lib/metrics.js   custom throughput / latency / error-rate metrics
  lib/summary.js   handleSummary reporting (stdout + JSON artifact)
  smoke.js  api-read.js  run-trigger.js  workspace-lifecycle.js
```
