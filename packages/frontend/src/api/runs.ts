import { fetchApi, BASE_URL } from './http';
import type { Run, Report, QueueStatus, SearchResult } from './types';

export interface CreateRunRequest { environment: string; mode?: string; terraformVersion?: string; sourceRef?: { repository: string; commitSha: string }; initiatedBy: string; }
export interface RunStatusEvent { runId: string; stage: string; status: string; timestamp: string; }
export interface RunSearchParams { query?: string; statuses?: string[]; dateFrom?: string; dateTo?: string; workspaceId?: string; environment?: string; sortBy?: 'createdAt' | 'duration' | 'status'; sortDir?: 'asc' | 'desc'; page?: number; pageSize?: number; }
export interface RunSearchItem { id: string; correlationId: string; environment: string; status: string; initiatedBy: string; createdAt: string; durationMs: number | null; sourceRef?: { repository: string; commitSha: string }; }
export interface DestroyPreviewResource { type: string; name: string; address: string; provider: string; instanceCount: number; }
export interface CostBreakdownDto { runId: string; totalMonthlyCost: number; previousMonthlyCost: number; delta: number; status: 'available' | 'unavailable'; resources: { name: string; type: string; action: string; monthlyCost: number; previousCost: number; delta: number }[]; }

export function triggerRun(req: CreateRunRequest) { return fetchApi<{ runId: string }>('/api/v1/runs', { method: 'POST', body: JSON.stringify(req) }); }
export interface RunFilters { environment?: string; status?: string; }
export function listRuns(filters?: RunFilters) { const p = new URLSearchParams(); if (filters?.environment) p.set('environment', filters.environment); if (filters?.status) p.set('status', filters.status); const qs = p.toString(); return fetchApi<Run[]>(`/api/v1/runs${qs ? `?${qs}` : ''}`); }
export function getRun(runId: string) { return fetchApi<Run>(`/api/v1/runs/${runId}`); }
export function getRunReport(runId: string) { return fetchApi<Report>(`/api/v1/runs/${runId}/report`); }
export function cancelRun(runId: string) { return fetchApi<void>(`/api/v1/runs/${runId}`, { method: 'DELETE' }); }
export function getQueueStatus() { return fetchApi<QueueStatus>('/api/v1/queue/status'); }
export function applyRun(runId: string) { return fetchApi<{ status: string; message: string }>(`/api/v1/runs/${runId}/apply`, { method: 'POST' }); }
export function discardRun(runId: string) { return fetchApi<{ status: string; runId: string }>(`/api/v1/runs/${runId}/discard`, { method: 'POST' }); }
export function listWorkspaceRuns(workspaceId: string) { return fetchApi<Run[]>(`/api/v1/workspaces/${workspaceId}/runs`); }
export function destroyPreview(workspaceId: string) { return fetchApi<any>('/api/v1/runs/destroy-preview', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function destroyWorkspaceResources(workspaceId: string) { return fetchApi<any>('/api/v1/runs/destroy', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function getDestroyStatus(workspaceId: string) { return fetchApi<any>(`/api/v1/runs/destroy-status/${workspaceId}`); }

export function searchRunsAdvanced(params: RunSearchParams) {
  const qs = new URLSearchParams();
  if (params.query) qs.set('query', params.query);
  if (params.statuses?.length) qs.set('statuses', params.statuses.join(','));
  if (params.dateFrom) qs.set('dateFrom', params.dateFrom);
  if (params.dateTo) qs.set('dateTo', params.dateTo);
  if (params.workspaceId) qs.set('workspaceId', params.workspaceId);
  if (params.environment) qs.set('environment', params.environment);
  if (params.sortBy) qs.set('sortBy', params.sortBy);
  if (params.sortDir) qs.set('sortDir', params.sortDir);
  if (params.page) qs.set('page', String(params.page));
  if (params.pageSize) qs.set('pageSize', String(params.pageSize));
  return fetchApi<SearchResult<RunSearchItem>>(`/api/v1/runs/search?${qs}`);
}

export function subscribeToRunEvents(runId: string, onEvent: (event: RunStatusEvent) => void): EventSource {
  const es = new EventSource(`${BASE_URL}/api/v1/events/${runId}`);
  es.onmessage = (msg) => { try { onEvent(JSON.parse(msg.data)); } catch {} };
  return es;
}

// Policy results on runs
export function getPolicyResults(runId: string) { return fetchApi<any>(`/api/v1/runs/${runId}/policy-results`); }
export function overridePolicy(runId: string, comment?: string) { return fetchApi<any>(`/api/v1/runs/${runId}/policy-override`, { method: 'POST', body: JSON.stringify({ comment }) }); }
export function getRunCostEstimate(runId: string) { return fetchApi<any>(`/api/v1/runs/${runId}/cost-estimate`); }
