// Shared configuration for the k6 load-test suite (Requirements 18.3, 18.4).
//
// Every knob is driven by an environment variable so the same scripts run against local,
// staging, or production-like instances without edits:
//
//   BASE_URL, TOKEN (or AUTH_TOKEN), CSRF_TOKEN, ORG_ID, USER_EMAIL, USER_PASSWORD, TOTP_CODE,
//   VUS, RAMP_UP, STEADY, RAMP_DOWN, RATE, ARRIVAL_DURATION, WORKSPACE_ID,
//   P95_MS, P99_MS, ERROR_RATE, RESULTS_DIR, INSECURE_SKIP_TLS

export const BASE_URL = (__ENV.BASE_URL || 'http://localhost:5000').replace(/\/+$/, '');

// TOKEN is the short form; AUTH_TOKEN is accepted as an alias.
export const AUTH_TOKEN = __ENV.TOKEN || __ENV.AUTH_TOKEN || '';
export const CSRF_TOKEN = __ENV.CSRF_TOKEN || '';
export const ORG_ID = __ENV.ORG_ID || '';

// Existing workspace used by the run-trigger script (avoids creating one per iteration).
export const WORKSPACE_ID = __ENV.WORKSPACE_ID || '';

export const USER_EMAIL = __ENV.USER_EMAIL || '';
export const USER_PASSWORD = __ENV.USER_PASSWORD || '';
export const TOTP_CODE = __ENV.TOTP_CODE || '';

export const RESULTS_DIR = (__ENV.RESULTS_DIR || 'load/results').replace(/\/+$/, '');

// Terraform sources used by the workspace-lifecycle script. Must exist on the API host.
export const TF_DIR = __ENV.TF_DIR || 'test-terraform';
export const TFVARS_FILE = __ENV.TFVARS_FILE || 'test-terraform/terraform.tfvars.json';
export const ENVIRONMENT_NAME = __ENV.ENVIRONMENT_NAME || 'dev';

export function num(name, fallback) {
  const raw = __ENV[name];
  if (raw === undefined || raw === '') return fallback;
  const parsed = Number(raw);
  return Number.isFinite(parsed) ? parsed : fallback;
}

export function str(name, fallback) {
  const raw = __ENV[name];
  return raw === undefined || raw === '' ? fallback : raw;
}

export function bool(name, fallback) {
  const raw = __ENV[name];
  if (raw === undefined || raw === '') return fallback;
  return ['1', 'true', 'yes', 'on'].indexOf(String(raw).toLowerCase()) !== -1;
}

/** Latency / error-rate budget shared by every scenario (Requirement 18.4). */
export const budget = {
  p95: num('P95_MS', 1000),
  p99: num('P99_MS', 2500),
  errorRate: num('ERROR_RATE', 0.05),
};

/**
 * Baseline thresholds: error rate, aggregate latency percentiles, and check pass rate.
 * `extra` lets a scenario add tag-scoped sub-metrics such as
 * `'api_latency_ms{endpoint:list_workspaces}': ['p(95)<800']`, which also makes those
 * endpoints appear individually in the end-of-run report.
 */
export function baseThresholds(extra) {
  return Object.assign(
    {
      api_error_rate: [`rate<${budget.errorRate}`],
      api_latency_ms: [`p(95)<${budget.p95}`, `p(99)<${budget.p99}`],
      http_req_failed: [`rate<${budget.errorRate}`],
      checks: [`rate>${1 - budget.errorRate}`],
    },
    extra || {}
  );
}

/** Ramp-up → steady-state → ramp-down VU profile. */
export function rampingStages() {
  const target = num('VUS', 10);
  return [
    { duration: str('RAMP_UP', '30s'), target: target },
    { duration: str('STEADY', '1m'), target: target },
    { duration: str('RAMP_DOWN', '20s'), target: 0 },
  ];
}

/** Fixed arrival-rate profile for throughput-oriented scenarios. */
export function arrivalRate() {
  const rate = num('RATE', 5);
  return {
    executor: 'constant-arrival-rate',
    rate: rate,
    timeUnit: '1s',
    duration: str('ARRIVAL_DURATION', '1m'),
    preAllocatedVUs: Math.max(2, rate * 2),
    maxVUs: Math.max(10, rate * 10),
  };
}

/** Options every scenario shares (TLS handling, summary percentiles, tag cardinality). */
export const commonOptions = {
  insecureSkipTLSVerify: bool('INSECURE_SKIP_TLS', false),
  summaryTrendStats: ['avg', 'min', 'med', 'p(95)', 'p(99)', 'max'],
  noConnectionReuse: false,
};
