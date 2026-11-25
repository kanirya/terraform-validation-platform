import { fetchApi } from './http';

// The three supported environment tiers (Requirement 6.1).
export const ENVIRONMENT_TIERS = ['development', 'staging', 'production'] as const;
export type EnvironmentTier = typeof ENVIRONMENT_TIERS[number];

export interface WorkspaceDetail { id: string; name: string; terraformDirectoryPath: string; tfvarsFilePath: string; environmentName: string; environmentTier: string; createdAt: string; updatedAt: string; }
export interface CreateWorkspaceRequest { name: string; terraformDirectoryPath: string; tfvarsFilePath: string; environmentName: string; environmentTier?: string; }
export interface FilesystemEntry { name: string; fullPath: string; type: 'Directory' | 'File'; sizeBytes: number | null; }
export interface EffectivePermissions { accessLevel: string; canPlan: boolean; canApply: boolean; canDestroy: boolean; canManageVariables: boolean; canManageSettings: boolean; canDelete: boolean; contributingTeams: string[]; }

export function createWorkspace(req: CreateWorkspaceRequest) { return fetchApi<WorkspaceDetail>('/api/v1/workspaces', { method: 'POST', body: JSON.stringify(req) }); }
export function listWorkspaces(environment?: string, tags?: string[], environmentTier?: string) { const p = new URLSearchParams(); if (environment) p.set('environment', environment); if (environmentTier) p.set('environmentTier', environmentTier); if (tags?.length) p.set('tags', tags.join(',')); const qs = p.toString(); return fetchApi<WorkspaceDetail[]>(`/api/v1/workspaces${qs ? `?${qs}` : ''}`); }
export function getWorkspace(id: string) { return fetchApi<WorkspaceDetail>(`/api/v1/workspaces/${id}`); }
export function updateWorkspace(id: string, req: Partial<CreateWorkspaceRequest>, confirmDowngrade?: boolean) { const qs = confirmDowngrade ? '?confirmDowngrade=true' : ''; return fetchApi<WorkspaceDetail>(`/api/v1/workspaces/${id}${qs}`, { method: 'PUT', body: JSON.stringify(req) }); }

/**
 * Detects the 409 DOWNGRADE_CONFIRMATION_REQUIRED response the API returns when a workspace is
 * being changed from production to a lower tier (Requirement 6.6). The `fetchApi` helper throws
 * `Error("API 409: <body>")`, so we parse the embedded JSON to recover the structured detail.
 */
export interface DowngradeConfirmation { currentTier: string; targetTier: string; message: string; }
export function parseDowngradeConfirmation(err: unknown): DowngradeConfirmation | null {
  const msg = err instanceof Error ? err.message : String(err);
  if (!msg.includes('API 409')) return null;
  const match = msg.match(/API \d+:\s*([\s\S]+)$/);
  if (!match) return null;
  try {
    const body = JSON.parse(match[1]);
    const e = body?.error;
    if (e?.code === 'DOWNGRADE_CONFIRMATION_REQUIRED') {
      return { currentTier: e.currentTier ?? 'production', targetTier: e.targetTier ?? '', message: e.message ?? 'This change reduces protections.' };
    }
  } catch { /* not JSON — fall through */ }
  return null;
}
export function deleteWorkspace(id: string) { return fetchApi<void>(`/api/v1/workspaces/${id}`, { method: 'DELETE' }); }
export function triggerWorkspaceRun(id: string, refreshFirst?: boolean) { return fetchApi<{ runId: string }>(`/api/v1/workspaces/${id}/runs${refreshFirst ? '?refreshFirst=true' : ''}`, { method: 'POST' }); }
export function getWorkspacePermissions(workspaceId: string) { return fetchApi<EffectivePermissions>(`/api/v1/workspaces/${workspaceId}/permissions`); }
export function getAvailableTeamsForWorkspace(workspaceId: string) { return fetchApi<any[]>(`/api/v1/workspaces/${workspaceId}/available-teams`); }
export function updateWorkspaceTags(workspaceId: string, tags: string[]) { return fetchApi<string[]>(`/api/v1/workspaces/${workspaceId}/tags`, { method: 'PUT', body: JSON.stringify(tags) }); }
export function getOrgTags(prefix?: string) { return fetchApi<string[]>(`/api/v1/workspaces/tags${prefix ? `?prefix=${encodeURIComponent(prefix)}` : ''}`); }
export function browseFilesystem(path?: string, extensionFilter?: string) { const p = new URLSearchParams(); if (path) p.set('path', path); if (extensionFilter) p.set('extensionFilter', extensionFilter); return fetchApi<FilesystemEntry[]>(`/api/v1/filesystem/browse?${p}`); }
export function getEnvironments() { return fetchApi<{ name: string; config: Record<string, unknown> }[]>('/api/v1/environments'); }

// Alias for backward compat
export const listWorkspacesWithTags = listWorkspaces;
