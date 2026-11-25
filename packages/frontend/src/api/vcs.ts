import { fetchApi } from './http';

export interface VcsConnectionDto { connected: boolean; id?: string; provider?: string; repositoryUrl?: string; branch?: string; terraformDirectory?: string; tfvarsPath?: string; organizationName?: string; projectName?: string; lastCommitSha?: string; lastSyncError?: string; lastSyncedAt?: string; }
export interface VcsRepo { id: string | number; name: string; fullName: string; htmlUrl: string; cloneUrl: string; defaultBranch: string; isPrivate: boolean; project?: string; }
export interface VcsProviderDto { id: string; name: string; provider: string; organizationName?: string; gitHubUsername?: string; isConnected: boolean; lastError?: string; createdAt: string; updatedAt: string; }
export interface RepoBrowseResult { files: { name: string; type: string; path: string }[]; tfDirectories: string[]; tfvarsFiles: string[]; error?: string; }

export function connectVcs(workspaceId: string, req: Record<string, any>) { return fetchApi<VcsConnectionDto>(`/api/v1/workspaces/${workspaceId}/vcs`, { method: 'POST', body: JSON.stringify(req) }); }
export function getVcs(workspaceId: string) { return fetchApi<VcsConnectionDto>(`/api/v1/workspaces/${workspaceId}/vcs`); }
export function updateVcs(workspaceId: string, req: Record<string, any>) { return fetchApi<VcsConnectionDto>(`/api/v1/workspaces/${workspaceId}/vcs`, { method: 'PUT', body: JSON.stringify(req) }); }
export function disconnectVcs(workspaceId: string) { return fetchApi<void>(`/api/v1/workspaces/${workspaceId}/vcs`, { method: 'DELETE' }); }
export function syncVcs(workspaceId: string) { return fetchApi<{ success: boolean; localPath?: string; commitSha?: string; error?: string }>(`/api/v1/workspaces/${workspaceId}/vcs/sync`, { method: 'POST' }); }
export function testVcsConnection(req: Record<string, any>) { return fetchApi<{ success: boolean }>('/api/v1/vcs/test', { method: 'POST', body: JSON.stringify(req) }); }
export function listVcsRepos(req: Record<string, any>) { return fetchApi<VcsRepo[]>('/api/v1/vcs/repos', { method: 'POST', body: JSON.stringify(req) }); }
export function browseVcsRepo(req: Record<string, any>) { return fetchApi<RepoBrowseResult>('/api/v1/vcs/browse', { method: 'POST', body: JSON.stringify(req) }); }

// VCS Providers
export function listVcsProviders() { return fetchApi<VcsProviderDto[]>('/api/v1/vcs-providers'); }
export function createVcsProvider(req: Record<string, any>) { return fetchApi<VcsProviderDto>('/api/v1/vcs-providers', { method: 'POST', body: JSON.stringify(req) }); }
export function updateVcsProvider(id: string, req: Record<string, any>) { return fetchApi<VcsProviderDto>(`/api/v1/vcs-providers/${id}`, { method: 'PUT', body: JSON.stringify(req) }); }
export function testVcsProvider(id: string) { return fetchApi<{ success: boolean; username?: string; error?: string }>(`/api/v1/vcs-providers/${id}/test`, { method: 'POST' }); }
export function deleteVcsProvider(id: string) { return fetchApi<void>(`/api/v1/vcs-providers/${id}`, { method: 'DELETE' }); }
export function listProviderRepos(id: string, project?: string) { return fetchApi<VcsRepo[]>(`/api/v1/vcs-providers/${id}/repos${project ? `?project=${encodeURIComponent(project)}` : ''}`); }
export function browseProviderRepo(providerId: string, req: Record<string, any>) { return fetchApi<RepoBrowseResult>(`/api/v1/vcs-providers/${providerId}/browse`, { method: 'POST', body: JSON.stringify(req) }); }
