// Write-path load test: create → read → list → delete a workspace per iteration.
//
// Exercises the workspace endpoints that carry database writes and audit logging, and reports
// throughput, latency, and error rate for each (Requirements 18.3, 18.4).
//
// Each iteration deletes the workspace it created, so the target's data set stays stable.
// Point this at a non-production instance: it creates real workspace rows.
//
//   k6 run load/workspace-lifecycle.js -e BASE_URL=http://localhost:5000 -e AUTH_TOKEN=$TOKEN \
//        -e VUS=5 -e TF_DIR=test-terraform -e TFVARS_FILE=test-terraform/terraform.tfvars.json

import { group, sleep } from 'k6';
import { apiDelete, apiGet, apiPost, authenticate, safeJson } from './lib/client.js';
import {
  ENVIRONMENT_NAME,
  TFVARS_FILE,
  TF_DIR,
  baseThresholds,
  budget,
  commonOptions,
  num,
  str,
} from './lib/config.js';
import { summaryHandler } from './lib/summary.js';

const perEndpoint = {};
['create_workspace', 'get_workspace', 'list_workspaces', 'delete_workspace'].forEach(function (n) {
  perEndpoint[`api_latency_ms{endpoint:${n}}`] = [`p(95)<${budget.p95}`, `p(99)<${budget.p99}`];
  perEndpoint[`api_error_rate{endpoint:${n}}`] = [`rate<${budget.errorRate}`];
});

export const options = Object.assign({}, commonOptions, {
  stages: [
    { duration: str('RAMP_UP', '20s'), target: num('VUS', 5) },
    { duration: str('STEADY', '1m'), target: num('VUS', 5) },
    { duration: str('RAMP_DOWN', '20s'), target: 0 },
  ],
  thresholds: baseThresholds(perEndpoint),
});

export function setup() {
  return authenticate();
}

export default function (auth) {
  const name = `k6-load-${__VU}-${__ITER}-${Date.now()}`;

  const created = group('create', function () {
    return apiPost('/api/v1/workspaces', {
      name: 'create_workspace',
      auth: auth,
      expect: [200, 201],
      body: {
        name: name,
        terraformDirectoryPath: TF_DIR,
        tfvarsFilePath: TFVARS_FILE,
        environmentName: ENVIRONMENT_NAME,
        environmentTier: 'development',
      },
    });
  });

  const body = safeJson(created.res);
  const workspaceId = body && (body.id || (body.workspace && body.workspace.id));

  group('read', function () {
    apiGet('/api/v1/workspaces', { name: 'list_workspaces', auth: auth });
    if (workspaceId) {
      apiGet(`/api/v1/workspaces/${workspaceId}`, { name: 'get_workspace', auth: auth });
    }
  });

  // Clean up so repeated runs do not grow the target's workspace table.
  if (workspaceId) {
    group('delete', function () {
      apiDelete(`/api/v1/workspaces/${workspaceId}`, {
        name: 'delete_workspace',
        auth: auth,
        expect: [200, 202, 204],
      });
    });
  }

  sleep(num('THINK_TIME', 1));
}

export const handleSummary = summaryHandler('workspace-lifecycle');
