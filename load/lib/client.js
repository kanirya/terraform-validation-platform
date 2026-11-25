// Thin API client wrapper: builds authenticated requests, records the custom metrics, and
// asserts the expected status (Requirements 18.3, 18.4).

import http from 'k6/http';
import { check } from 'k6';
import { recordResponse } from './metrics.js';
import {
  BASE_URL,
  AUTH_TOKEN,
  CSRF_TOKEN,
  ORG_ID,
  USER_EMAIL,
  USER_PASSWORD,
  TOTP_CODE,
} from './config.js';

/**
 * Resolves credentials once, in `setup()`, so the auth endpoint's rate limiter is not
 * hammered by every VU. Prefers an explicit AUTH_TOKEN; otherwise logs in with
 * USER_EMAIL / USER_PASSWORD.
 * @returns {{token: string, csrfToken: string}}
 */
export function authenticate() {
  if (AUTH_TOKEN) {
    return { token: AUTH_TOKEN, csrfToken: CSRF_TOKEN };
  }

  if (!USER_EMAIL || !USER_PASSWORD) {
    throw new Error(
      'No credentials supplied. Set AUTH_TOKEN, or USER_EMAIL and USER_PASSWORD. See load/README.md.'
    );
  }

  const payload = { email: USER_EMAIL, password: USER_PASSWORD };
  if (TOTP_CODE) payload.totpCode = TOTP_CODE;

  const res = http.post(`${BASE_URL}/api/v1/auth/login`, JSON.stringify(payload), {
    headers: { 'Content-Type': 'application/json' },
    tags: { endpoint: 'login' },
  });

  if (res.status !== 200) {
    throw new Error(`Login failed with status ${res.status}: ${String(res.body).slice(0, 200)}`);
  }

  const body = res.json();
  if (!body || !body.token) {
    throw new Error(
      'Login succeeded but returned no token (two-factor or MFA setup may be required). ' +
        'Supply TOTP_CODE, or pass a pre-issued AUTH_TOKEN.'
    );
  }

  return { token: body.token, csrfToken: body.csrfToken || '' };
}

function headersFor(auth, hasBody) {
  const headers = { Accept: 'application/json' };
  if (hasBody) headers['Content-Type'] = 'application/json';
  if (auth && auth.token) headers.Authorization = `Bearer ${auth.token}`;
  if (auth && auth.csrfToken) headers['X-CSRF-Token'] = auth.csrfToken;
  if (ORG_ID) headers['X-Organization-Id'] = ORG_ID;
  return headers;
}

/**
 * Issues a request, records throughput / latency / error-rate, and checks the status.
 * @param {string} method HTTP verb
 * @param {string} path path beginning with `/`
 * @param {object} opts {name, auth, body, expect, timeout}
 * @returns {{res: object, ok: boolean}}
 */
export function apiRequest(method, path, opts) {
  const o = opts || {};
  const name = o.name || `${method} ${path}`;
  const expect = o.expect || [200];
  const hasBody = o.body !== undefined && o.body !== null;

  const res = http.request(method, `${BASE_URL}${path}`, hasBody ? JSON.stringify(o.body) : null, {
    headers: headersFor(o.auth, hasBody),
    tags: { endpoint: name },
    timeout: o.timeout || '30s',
  });

  const ok = expect.indexOf(res.status) !== -1;
  recordResponse(res, name, ok);
  check(res, { [`${name} -> ${expect.join('/')}`]: () => ok }, { endpoint: name });

  return { res: res, ok: ok };
}

export const apiGet = (path, opts) => apiRequest('GET', path, opts);
export const apiPost = (path, opts) => apiRequest('POST', path, opts);
export const apiPut = (path, opts) => apiRequest('PUT', path, opts);
export const apiDelete = (path, opts) => apiRequest('DELETE', path, opts);

/** Best-effort JSON parse — load scripts must never crash on an unexpected body. */
export function safeJson(res) {
  try {
    return res.json();
  } catch (e) {
    return null;
  }
}

/** Pulls an array of items out of the common response envelopes used by the API. */
export function itemsOf(body) {
  if (!body) return [];
  if (Array.isArray(body)) return body;
  if (Array.isArray(body.items)) return body.items;
  if (Array.isArray(body.data)) return body.data;
  if (Array.isArray(body.results)) return body.results;
  if (Array.isArray(body.workspaces)) return body.workspaces;
  if (Array.isArray(body.runs)) return body.runs;
  return [];
}
