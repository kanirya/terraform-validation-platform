// End-of-run reporting: emits request throughput, latency percentiles, and error rate for the
// targeted endpoints, both to stdout and to a JSON artifact (Requirement 18.4).
//
// Deliberately dependency-free (no jslib.k6.io imports) so the scripts run in air-gapped CI.

import { RESULTS_DIR } from './config.js';

function fixed(value, digits) {
  if (value === undefined || value === null || Number.isNaN(value)) return 'n/a';
  return Number(value).toFixed(digits === undefined ? 2 : digits);
}

function pad(text, width) {
  const s = String(text);
  return s.length >= width ? s : s + ' '.repeat(width - s.length);
}

function padLeft(text, width) {
  const s = String(text);
  return s.length >= width ? s : ' '.repeat(width - s.length) + s;
}

function metric(data, name) {
  const m = data.metrics[name];
  return m ? m.values : null;
}

/** Extracts the `endpoint` tag value from a sub-metric key like `api_latency_ms{endpoint:x}`. */
function endpointOf(key, base) {
  const prefix = `${base}{endpoint:`;
  if (key.indexOf(prefix) !== 0) return null;
  return key.slice(prefix.length, key.length - 1);
}

function collectEndpoints(data) {
  const byEndpoint = {};
  Object.keys(data.metrics).forEach((key) => {
    const latencyEndpoint = endpointOf(key, 'api_latency_ms');
    if (latencyEndpoint) {
      byEndpoint[latencyEndpoint] = byEndpoint[latencyEndpoint] || {};
      byEndpoint[latencyEndpoint].latency = data.metrics[key].values;
    }
    const errorEndpoint = endpointOf(key, 'api_error_rate');
    if (errorEndpoint) {
      byEndpoint[errorEndpoint] = byEndpoint[errorEndpoint] || {};
      byEndpoint[errorEndpoint].errors = data.metrics[key].values;
    }
    const countEndpoint = endpointOf(key, 'api_requests_total');
    if (countEndpoint) {
      byEndpoint[countEndpoint] = byEndpoint[countEndpoint] || {};
      byEndpoint[countEndpoint].count = data.metrics[key].values;
    }
  });
  return byEndpoint;
}

function thresholdReport(data) {
  const failures = [];
  Object.keys(data.metrics).forEach((name) => {
    const thresholds = data.metrics[name].thresholds || {};
    Object.keys(thresholds).forEach((expr) => {
      const entry = thresholds[expr];
      const failed = entry === true ? false : entry && entry.ok === false;
      if (failed) failures.push(`${name} ${expr}`);
    });
  });
  return failures;
}

/**
 * Renders the throughput / latency / error-rate report.
 * @param {string} scenario scenario name
 * @param {object} data k6 summary data
 */
export function renderReport(scenario, data) {
  const requests = metric(data, 'api_requests_total');
  const latency = metric(data, 'api_latency_ms');
  const errorRate = metric(data, 'api_error_rate');
  const errors = metric(data, 'api_errors_total');
  const durationMs = (data.state && data.state.testRunDurationMs) || 0;

  const lines = [];
  lines.push('');
  lines.push(`k6 load test report: ${scenario}`);
  lines.push('='.repeat(60));
  lines.push(`duration            ${fixed(durationMs / 1000)} s`);
  lines.push(`requests            ${requests ? requests.count : 0}`);
  lines.push(`throughput          ${fixed(requests ? requests.rate : 0)} req/s`);
  lines.push(`errors              ${errors ? errors.count : 0}`);
  lines.push(
    `error rate          ${fixed(errorRate ? errorRate.rate * 100 : 0)} %` +
      (errorRate && errorRate.passes !== undefined
        ? ` (${errorRate.fails === undefined ? 0 : errorRate.fails} of ${
            (errorRate.passes || 0) + (errorRate.fails || 0)
          } failed)`
        : '')
  );
  if (latency) {
    lines.push(
      `latency ms          avg ${fixed(latency.avg)}  med ${fixed(latency.med)}  ` +
        `p95 ${fixed(latency['p(95)'])}  p99 ${fixed(latency['p(99)'])}  max ${fixed(latency.max)}`
    );
  }

  const byEndpoint = collectEndpoints(data);
  const names = Object.keys(byEndpoint).sort();
  if (names.length > 0) {
    lines.push('');
    lines.push('per-endpoint (tag-scoped sub-metrics)');
    lines.push(
      `${pad('endpoint', 42)}${padLeft('reqs', 8)}${padLeft('p95 ms', 10)}${padLeft(
        'p99 ms',
        10
      )}${padLeft('err %', 8)}`
    );
    lines.push('-'.repeat(78));
    names.forEach((name) => {
      const e = byEndpoint[name];
      lines.push(
        pad(name, 42) +
          padLeft(e.count ? e.count.count : '-', 8) +
          padLeft(e.latency ? fixed(e.latency['p(95)'], 1) : '-', 10) +
          padLeft(e.latency ? fixed(e.latency['p(99)'], 1) : '-', 10) +
          padLeft(e.errors ? fixed(e.errors.rate * 100, 2) : '-', 8)
      );
    });
  }

  const failures = thresholdReport(data);
  lines.push('');
  if (failures.length === 0) {
    lines.push('thresholds          PASS');
  } else {
    lines.push(`thresholds          FAIL (${failures.length})`);
    failures.forEach((f) => lines.push(`  - ${f}`));
  }
  lines.push('');
  return lines.join('\n');
}

/**
 * Builds the `handleSummary` return value: human-readable report on stdout plus a JSON
 * artifact under RESULTS_DIR for CI to archive.
 */
export function buildSummary(scenario, data) {
  const out = {};
  out.stdout = renderReport(scenario, data);
  out[`${RESULTS_DIR}/${scenario}-summary.json`] = JSON.stringify(
    {
      scenario: scenario,
      generatedAt: new Date().toISOString(),
      durationMs: (data.state && data.state.testRunDurationMs) || 0,
      thresholdFailures: thresholdReport(data),
      metrics: data.metrics,
    },
    null,
    2
  );
  return out;
}

/** Convenience factory: `export const handleSummary = summaryHandler('api-read');` */
export function summaryHandler(scenario) {
  return function (data) {
    return buildSummary(scenario, data);
  };
}
