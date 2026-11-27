export const BASE_URL = (import.meta as any).env?.VITE_API_BASE_URL ?? 'http://localhost:5000';

const AWS_KEY_PATTERN = /(?:AKIA[0-9A-Z]{16}|(?:[A-Za-z0-9/+=]{40}))/g;

export function sanitize(text: string): string {
  return text.replace(AWS_KEY_PATTERN, '***REDACTED***');
}

function getOrgId(): string | null {
  return sessionStorage.getItem('selected_org') ?? localStorage.getItem('selected_org');
}

function getCsrfToken(): string | null {
  // Read CSRF token from a non-httpOnly cookie (e.g., XSRF-TOKEN)
  const match = document.cookie.match(/(?:^|;\s*)XSRF-TOKEN=([^;]*)/);
  if (match) return decodeURIComponent(match[1]);
  // Fallback: read from meta tag
  const meta = document.querySelector('meta[name="csrf-token"]');
  return meta?.getAttribute('content') ?? null;
}

function clearAuthAndRedirect(): void {
  window.location.href = '/login';
}

export async function fetchApi<T>(path: string, options: RequestInit = {}): Promise<T> {
  const orgId = getOrgId();
  const csrfToken = getCsrfToken();
  const headers: Record<string, string> = {
    'Content-Type': 'application/json',
    ...(options.headers as Record<string, string> ?? {}),
  };
  if (orgId) headers['X-Organization-Id'] = orgId;
  if (csrfToken) headers['X-CSRF-Token'] = csrfToken;

  const res = await fetch(`${BASE_URL}${path}`, {
    ...options,
    headers,
    credentials: 'include',
  });

  // Handle 401: redirect to login (session cookie is invalid/expired)
  const skipRedirectPaths = ['/api/v1/auth/login', '/api/v1/auth/register', '/api/v1/auth/me', '/api/v1/auth/organizations', '/api/v1/auth/forgot-password', '/api/v1/auth/reset-password'];
  if (res.status === 401 && !skipRedirectPaths.includes(path)) {
    clearAuthAndRedirect();
    throw new Error('Session expired. Redirecting to login.');
  }

  if (!res.ok) {
    const body = await res.text();
    // Show the API's own message ({ error: { message } } or { error: "..." }) rather than raw JSON.
    // The error code is kept in front of the message because callers match on it (e.g. DUPLICATE).
    let message = body;
    try {
      const parsed = JSON.parse(body);
      const err = parsed?.error;
      if (typeof err === 'string') message = err;
      else if (err?.message) message = err.code ? `${err.code}: ${err.message}` : err.message;
      else if (typeof parsed?.message === 'string') message = parsed.message;
    } catch { /* not JSON */ }
    throw new Error(`API ${res.status}: ${message}`);
  }

  if (res.status === 204) return undefined as T;
  return res.json() as Promise<T>;
}
