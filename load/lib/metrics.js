// Custom metrics shared by every load script (Requirement 18.4).
//
//   api_requests_total  Counter — request throughput. k6 reports both total and per-second rate.
//   api_errors_total    Counter — unexpected-status responses.
//   api_error_rate      Rate    — error-rate for the targeted endpoints.
//   api_latency_ms      Trend   — request latency (avg / p95 / p99 / max).
//   api_payload_bytes   Trend   — response size, useful when latency regressions are payload driven.
//
// Every sample carries an `endpoint` tag so results break down per endpoint while still
// aggregating cleanly across the run.

import { Counter, Rate, Trend } from 'k6/metrics';

export const apiRequests = new Counter('api_requests_total');
export const apiErrors = new Counter('api_errors_total');
export const apiErrorRate = new Rate('api_error_rate');
export const apiLatency = new Trend('api_latency_ms', true);
export const apiPayloadBytes = new Trend('api_payload_bytes');

/**
 * Records one response against the custom metrics.
 * @param {object} res k6 http response
 * @param {string} endpoint logical endpoint name used as the metric tag
 * @param {boolean} ok whether the response matched the expected status set
 */
export function recordResponse(res, endpoint, ok) {
  const tags = { endpoint: endpoint };
  apiRequests.add(1, tags);
  apiLatency.add(res.timings.duration, tags);
  apiErrorRate.add(!ok, tags);
  apiPayloadBytes.add(res.body ? res.body.length : 0, tags);
  if (!ok) apiErrors.add(1, tags);
}
