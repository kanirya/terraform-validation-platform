// Run-trigger load test: constant arrival rate against the run pipeline entry points
// (Requirements 18.3, 18.4).
//
// Per iteration it triggers a run on an existing workspace, lists the workspace's runs, and
// reads the newly created run's detail — the request mix a CI system produces when many
// workspaces are queued at once. Throughput is driven by a fixed arrival rate rather than a
// VU ramp, so the report shows how the queue endpoint holds up at a target req/s.
//
// Requires an existing workspace id, since queueing runs against freshly created workspaces
// would measure workspace creation rather than the run pipeline:
//
//   k6 run load/run-trigger.js -e BASE_URL=http://localhost:5000 -e TOKEN=$TOKEN \
//        -e WORKSPACE_ID=<guid> -e RATE=3 -e ARRIVAL_DURATION=1m
//
// This queues real terraform runs. Point it at a non-production instance.

import { group, sleep } from 'k6';
import { apiGet, apiPost, authenticate, safeJson } from './lib/client.js';
import {
  WORKSPACE_ID,
  arrivalRate,
  baseThresholds,
  budget,
  commonOptions,
  num,
} from './lib/config.js';
import { summaryHandler } from './lib/summary.js';

const perEndpoint = {};
['trigger_run', 'list_workspace_runs', 'get_run'].forEach(function (n) {
  perEndpoint[`api_latency_ms{endpoint:${n}}`] = [`p(95)<${budget.p95}`, `p(99)<${budget.p99}`];
  perEndpoint[`api_error_rate{endpoint:${n}}`] = [`rate<${budget.errorRate}`];
});

export const options = Object.assign({}, commonOptions, {
  scenarios: { run_trigger: arrivalRate() },
  thresholds: baseThresholds(perEndpoint),
});

export function setup() {
  const auth = authenticate();

  let workspaceId = WORKSPACE_ID;
  if (!workspaceId) {
    throw new Error('WORKSPACE_ID is required for run-trigger.js. See load/README.md.');
  }

  // Fail fast with a clear message rather than reporting a run of 404s.
  const probe = apiGet(`/api/v1/workspaces/${workspaceId}`, {
    name: 'get_workspace',
    auth: auth,
    expect: [200],
  });
  if (!probe.ok) {
    throw new Error(`Workspace ${workspaceId} not reachable (status ${probe.res.status}).`);
  }

  return { auth: auth, workspaceId: workspaceId };
}

export default function (data) {
  const auth = data.auth;
  const workspaceId = data.workspaceId;

  const triggered = group('trigger', function () {
    return apiPost(`/api/v1/workspaces/${workspaceId}/runs`, {
      name: 'trigger_run',
      auth: auth,
      expect: [200, 201, 202],
      body: {},
    });
  });

  const runId = (safeJson(triggered.res) || {}).runId;

  group('read back', function () {
    apiGet(`/api/v1/workspaces/${workspaceId}/runs`, {
      name: 'list_workspace_runs',
      auth: auth,
    });
    if (runId) {
      apiGet(`/api/v1/runs/${runId}`, { name: 'get_run', auth: auth });
    }
  });

  sleep(num('THINK_TIME', 1));
}

export const handleSummary = summaryHandler('run-trigger');
