import { fetchApi } from './http';

export interface DriftScheduleDto { workspaceId: string; enabled: boolean; intervalHours: number; lastRunAt?: string; nextRunAt?: string; }
export interface DriftReportDto { id: string; workspaceId: string; status: string; totalResources: number; driftCount: number; driftedResources?: string; detectedAt: string; errorMessage?: string; }
export interface RunTriggerDto { id: string; sourceWorkspaceId: string; destinationWorkspaceId: string; organizationId: string; createdBy: string; createdAt: string; }

export function getDriftSchedule(workspaceId: string) { return fetchApi<DriftScheduleDto>(`/api/v1/workspaces/${workspaceId}/drift-schedule`); }
export function updateDriftSchedule(workspaceId: string, req: { enabled: boolean; intervalHours: number }) { return fetchApi<DriftScheduleDto>(`/api/v1/workspaces/${workspaceId}/drift-schedule`, { method: 'PUT', body: JSON.stringify(req) }); }
export function triggerDriftCheck(workspaceId: string) { return fetchApi<DriftReportDto>(`/api/v1/workspaces/${workspaceId}/drift-check`, { method: 'POST' }); }
export function listDriftReports(workspaceId: string, page?: number, pageSize?: number) { const p = new URLSearchParams(); if (page) p.set('page', String(page)); if (pageSize) p.set('pageSize', String(pageSize)); return fetchApi<any>(`/api/v1/workspaces/${workspaceId}/drift-reports?${p}`); }

// Run Triggers
export function getRunTriggers(workspaceId: string) { return fetchApi<RunTriggerDto[]>(`/api/v1/workspaces/${workspaceId}/run-triggers`); }
export function createRunTrigger(req: { sourceWorkspaceId: string; destinationWorkspaceId: string }) { return fetchApi<RunTriggerDto>('/api/v1/run-triggers', { method: 'POST', body: JSON.stringify(req) }); }
export function deleteRunTrigger(id: string) { return fetchApi<void>(`/api/v1/run-triggers/${id}`, { method: 'DELETE' }); }
export function getRunTriggerExecutions(triggerId: string, page?: number, pageSize?: number) { const p = new URLSearchParams(); if (page) p.set('page', String(page)); if (pageSize) p.set('pageSize', String(pageSize)); return fetchApi<any>(`/api/v1/run-triggers/${triggerId}/executions?${p}`); }
