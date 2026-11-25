import { fetchApi, BASE_URL } from './http';

// ---------------------------------------------------------------------------
// Audit Trail (Requirements 25, 26)
// ---------------------------------------------------------------------------

/** Summary shape returned by GET /api/v1/audit-logs (list rows). */
export interface AuditEntryDto {
  id: string;
  timestamp: string;
  /** Convenience actor label: email when known, otherwise the user id. */
  actor: string;
  userId?: string;
  actorEmail?: string;
  action: string;
  resourceType: string;
  resourceId: string;
  outcome?: string;
  organizationId?: string;
  ipAddress?: string;
}

/** Full shape returned by GET /api/v1/audit-logs/{id} (detail panel). */
export interface AuditEntryDetailDto extends AuditEntryDto {
  targetEnvironment?: string;
  targetRunId?: string;
  correlationId?: string;
  /** JSON-encoded event payload; may contain before/after values for change events. */
  details?: string;
}

/** Paginated envelope returned by the list endpoint. */
export interface AuditLogPageDto {
  items: AuditEntryDto[];
  total: number;
  page: number;
  pageSize: number;
}

/** Server-side filters supported by the list and export endpoints. */
export interface AuditLogQuery {
  actor?: string;
  action?: string;
  resourceType?: string;
  dateFrom?: string;
  dateTo?: string;
  page?: number;
  pageSize?: number;
}

/** Supported export destination types (matches the backend `DestinationType` values). */
export type ExportDestinationType = 's3' | 'cloudwatch' | 'siem';

/** Shape returned by GET /api/v1/audit-export/destinations (mirrors the ExportDestination entity). */
export interface ExportDestinationDto {
  id: string;
  organizationId: string;
  destinationType: ExportDestinationType;
  name: string;
  // S3
  s3BucketName?: string | null;
  s3Prefix?: string | null;
  s3Region?: string | null;
  s3RoleArn?: string | null;
  // CloudWatch
  cwLogGroupName?: string | null;
  cwRegion?: string | null;
  cwRoleArn?: string | null;
  // SIEM
  siemWebhookUrl?: string | null;
  siemAuthHeader?: string | null;
  siemPayloadFormat?: string | null;
  isActive: boolean;
  createdAt: string;
}

/** Request body for creating / testing an export destination (matches ExportDestinationConfig). */
export interface ExportDestinationConfigInput {
  destinationType: ExportDestinationType;
  name: string;
  s3BucketName?: string;
  s3Prefix?: string;
  s3Region?: string;
  s3RoleArn?: string;
  cwLogGroupName?: string;
  cwRegion?: string;
  cwRoleArn?: string;
  siemWebhookUrl?: string;
  siemAuthHeader?: string;
  siemPayloadFormat?: string;
}

/** Result of a connectivity probe against a destination configuration. */
export interface ConnectivityTestResult {
  success: boolean;
  error?: string;
}

/** @deprecated Retained for backward compatibility; use {@link ExportDestinationDto}. */
export type AuditExportDestDto = ExportDestinationDto;

function buildQuery(params: Record<string, unknown>): string {
  const p = new URLSearchParams();
  Object.entries(params).forEach(([k, v]) => {
    if (v !== undefined && v !== null && v !== '') p.set(k, String(v));
  });
  const s = p.toString();
  return s ? `?${s}` : '';
}

/** Headers required for org-scoped requests that bypass fetchApi (e.g. blob downloads). */
function orgHeaders(): Record<string, string> {
  const headers: Record<string, string> = {};
  const orgId = sessionStorage.getItem('selected_org') ?? localStorage.getItem('selected_org');
  if (orgId) headers['X-Organization-Id'] = orgId;
  return headers;
}

/** CSRF header for state-changing requests that bypass fetchApi (mirrors the http helper). */
function csrfHeaders(): Record<string, string> {
  const match = document.cookie.match(/(?:^|;\s*)XSRF-TOKEN=([^;]*)/);
  const token = match ? decodeURIComponent(match[1]) : document.querySelector('meta[name="csrf-token"]')?.getAttribute('content') ?? null;
  return token ? { 'X-CSRF-Token': token } : {};
}

/** Requirement 26.1 — paginated audit log entries (newest first). */
export function getAuditLogs(params: AuditLogQuery) {
  return fetchApi<AuditLogPageDto>(`/api/v1/audit-logs${buildQuery(params as Record<string, unknown>)}`);
}

/** Requirement 26.2 — single audit entry with full payload. */
export function getAuditLogDetail(id: string) {
  return fetchApi<AuditEntryDetailDto>(`/api/v1/audit-logs/${id}`);
}

/** Requirement 26.3 — CSV export matching the applied server-side filters. */
export function exportAuditLogsCsv(params: AuditLogQuery) {
  return fetch(`${BASE_URL}/api/v1/audit-logs/export${buildQuery(params as Record<string, unknown>)}`, {
    credentials: 'include',
    headers: orgHeaders(),
  }).then((r) => {
    if (!r.ok) throw new Error(`Export failed: ${r.status}`);
    return r.blob();
  });
}

// --- Export destinations & retention (Requirement 26.4-26.6) ---------------

export function getAuditExportDestinations() {
  return fetchApi<ExportDestinationDto[]>('/api/v1/audit-export/destinations');
}

/**
 * Requirement 22.1-22.7 — create an export destination. The backend runs a connectivity probe
 * before persisting and returns HTTP 400 (surfaced here as a thrown Error carrying the detail)
 * when validation or the connectivity test fails, so the configuration is only saved once the
 * destination is confirmed reachable.
 */
export function createAuditExportDestination(config: ExportDestinationConfigInput) {
  return fetchApi<ExportDestinationDto>('/api/v1/audit-export/destinations', {
    method: 'POST',
    body: JSON.stringify(config),
  });
}

/**
 * Requirement 22.6 — probe destination connectivity without persisting. Resolves with
 * `{ success: false, error }` (rather than throwing) so the form can render inline feedback for
 * both the connected and unreachable cases.
 */
export async function testAuditExportDestination(
  config: ExportDestinationConfigInput,
): Promise<ConnectivityTestResult> {
  const res = await fetch(`${BASE_URL}/api/v1/audit-export/destinations/test`, {
    method: 'POST',
    credentials: 'include',
    headers: { 'Content-Type': 'application/json', ...orgHeaders(), ...csrfHeaders() },
    body: JSON.stringify(config),
  });
  const body = (await res.json().catch(() => ({}))) as { error?: string };
  return res.ok ? { success: true } : { success: false, error: body.error ?? `Connectivity test failed (${res.status})` };
}

export function deleteAuditExportDestination(id: string) {
  return fetchApi<{ message: string }>(`/api/v1/audit-export/destinations/${id}`, { method: 'DELETE' });
}
export function getRetentionPolicy() {
  return fetchApi<{ days: number | null }>('/api/v1/audit-export/retention');
}
export function updateRetentionPolicy(days: number | null) {
  return fetchApi<{ days: number | null }>('/api/v1/audit-export/retention', { method: 'PUT', body: JSON.stringify({ days }) });
}
