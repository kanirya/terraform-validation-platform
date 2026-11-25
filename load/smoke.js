// Smoke test: 1 VU, 1 iteration across the key read endpoints.
//
// Purpose is a fast "is the target up and are these scripts wired correctly" check before
// running the heavier profiles, and a runnable/reportable script for CI
// (Requirements 18.3, 18.4).
//
//   k6 run load/smoke.js -e BASE_URL=http://localhost:5000 -e AUTH_TOKEN=$TOKEN

import { group } from 'k6';
import { apiGet, authenticate, itemsOf, safeJson } from './lib/client.js';
import { baseThresholds, commonOptions } from './lib/config.js';
import { summaryHandler } from './lib/summary.js';

export const options = Object.assign({}, commonOptions, {
  vus: 1,
  iterations: 1,
  thresholds: baseThresholds(),
});

export function setup() {
  return authenticate();
}

export default function (auth) {
  group('liveness', function () {
    apiGet('/healthz', { name: 'healthz', expect: [200] });
    apiGet('/api/v1/health', { name: 'health', expect: [200] });
  });

  group('read endpoints', function () {
    apiGet('/api/v1/dashboard', { name: 'dashboard', auth: auth });
    apiGet('/api/v1/environments', { name: 'list_environments', auth: auth });
    apiGet('/api/v1/runs', { name: 'list_runs', auth: auth });

    const workspaces = apiGet('/api/v1/workspaces', { name: 'list_workspaces', auth: auth });
    const first = itemsOf(safeJson(workspaces.res))[0];
    if (first && first.id) {
      apiGet(`/api/v1/workspaces/${first.id}`, { name: 'get_workspace', auth: auth });
      apiGet(`/api/v1/workspaces/${first.id}/runs`, { name: 'list_workspace_runs', auth: auth });
    }
  });
}

export const handleSummary = summaryHandler('smoke');
