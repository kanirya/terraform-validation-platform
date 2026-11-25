import { fetchApi } from './http';

export interface StateResource { mode: string; type: string; name: string; provider: string; address: string; instanceCount: number; instances: any[]; }
export interface StateOutput { value: unknown; type: string; sensitive: boolean; }
export interface StateData { hasState: boolean; message?: string; error?: string; metadata?: { version: number; terraformVersion: string; serial: number; lineage: string; lastModified: string; sizeBytes: number }; resourceCount?: number; resources?: StateResource[]; outputCount?: number; outputs?: Record<string, StateOutput>; }

export function getWorkspaceState(workspaceId: string) { return fetchApi<StateData>(`/api/v1/workspaces/${workspaceId}/state`); }
export function syncWorkspaceState(workspaceId: string) { return fetchApi<{ success: boolean; stage?: string; logs: string[]; error?: string }>(`/api/v1/workspaces/${workspaceId}/state/sync`, { method: 'POST' }); }
export function resetWorkspaceState(workspaceId: string) { return fetchApi<{ success: boolean; cleaned: string[]; message: string }>(`/api/v1/workspaces/${workspaceId}/state/reset`, { method: 'POST' }); }
