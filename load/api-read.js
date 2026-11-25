// Read-path load test: ramps VUs across the platform's highest-traffic GET endpoints
// (dashboard, workspaces, workspace detail, runs, run detail, environments, health) and
// reports throughput, latency percentiles, and error rate per endpoint
// (Requirements 18.3, 18.4).
//
//   k6 run load/api-read.js -e BASE_URL=https://platform.example.com -e AUTH_TOKEN=$TOKEN \
//        -e VUS=25 -e STEADY=3m

import { group, sleep } from 'k6';
import { apiGet, authenticate, itemsOf, safeJson } from './lib/client.js';
import { baseThresholds, budget, commonOptions, num, rampingStages } from './lib/config.js';
import { summaryHandler } from './lib/summary.js';

// Tag-scoped thresholds give per-endpoint p95/p99 and error-rate lines in the report.
const perEndpoint = {};
[
  'dashboard',
  'list_workspaces',
  'get_workspace',
  'list_runs',
  'get_run',
  'list_environments',
  'health',
].forEach(function (name) {
  perEndpoint[`api_latency_ms{endpoint:${name}}`] = [
    `p(95)<${budget.p95}`,
    `p(99)<${budget.p99}`,
  ];
  perEndpoint[`api_error_rate{endpoint:${name}}`] = [`rate<${budget.errorRate}`];
});

export const options = Object.assign({}, commonOptions, {
  stages: rampingStages(),
  thresholds: baseThresholds(perEndpoint),
});

const THINK_TIME = num('THINK_TIME', 1);

export function setup() {
  const auth = authenticate();

  // Discover ids once so VUs exercise detail endpoints without extra lookups.
  const workspaces = itemsOf(safeJson(apiGet('/api/v1/workspaces', {
    name: 'list_workspaces',
    auth: auth,
  }).res));
  const runs = itemsOf(safeJson(apiGet('/api/v1/runs', {
    name: 'list_runs',
    auth: auth,
  }).res));

  return {
    auth: auth,
    workspaceIds: workspaces.map((w) => w.id).filter(Boolean).slice(0, 20),
    runIds: runs.map((r) => r.id || r.runId).filter(Boolean).slice(0, 20),
  };
}

function pick(list) {
  if (!list || list.length === 0) return null;
  return list[Math.floor(Math.random() * list.length)];
}

export default function (data) {
  const auth = data.auth;

  group('overview', function () {
    apiGet('/api/v1/dashboard', { name: 'dashboard', auth: auth });
    apiGet('/api/v1/health', { name: 'health', expect: [200] });
  });

  group('workspaces', function () {
    apiGet('/api/v1/workspaces', { name: 'list_workspaces', auth: auth });
    const workspaceId = pick(data.workspaceIds);
    if (workspaceId) {
      apiGet(`/api/v1/workspaces/${workspaceId}`, { name: 'get_workspace', auth: auth });
    }
  });

  group('runs', function () {
    apiGet('/api/v1/runs', { name: 'list_runs', auth: auth });
    const runId = pick(data.runIds);
    if (runId) {
      apiGet(`/api/v1/runs/${runId}`, { name: 'get_run', auth: auth });
    }
  });

  group('environments', function () {
    apiGet('/api/v1/environments', { name: 'list_environments', auth: auth });
  });

  sleep(THINK_TIME);
}

export const handleSummary = summaryHandler('api-read');
