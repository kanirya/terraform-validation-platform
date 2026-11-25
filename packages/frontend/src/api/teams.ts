import { fetchApi } from './http';

export interface TeamDto { id: string; name: string; description?: string; organizationId: string; memberCount: number; workspaceCount: number; createdAt: string; }
export interface TeamDetail { id: string; name: string; description?: string; organizationId: string; members: { userId: string; email: string; fullName: string; role: string }[]; workspaces: { workspaceId: string; workspaceName: string; accessLevel: string; canPlan: boolean; canApply: boolean; canDestroy: boolean; canManageVariables: boolean; canManageSettings: boolean; canDelete: boolean }[]; }
export interface AvailableMember { userId: string; email: string; fullName: string; orgRole: string; }

export function listTeams(orgId?: string) { return fetchApi<TeamDto[]>(`/api/v1/teams${orgId ? `?orgId=${orgId}` : ''}`); }
export function getTeam(teamId: string) { return fetchApi<TeamDetail>(`/api/v1/teams/${teamId}`); }
export function createTeam(req: { organizationId: string; name: string; description?: string }) { return fetchApi<any>('/api/v1/teams', { method: 'POST', body: JSON.stringify(req) }); }
export function deleteTeam(teamId: string) { return fetchApi<void>(`/api/v1/teams/${teamId}`, { method: 'DELETE' }); }
export function addTeamMember(teamId: string, userId: string, role?: string) { return fetchApi<any>(`/api/v1/teams/${teamId}/members`, { method: 'POST', body: JSON.stringify({ userId, role }) }); }
export function removeTeamMember(teamId: string, userId: string) { return fetchApi<void>(`/api/v1/teams/${teamId}/members/${userId}`, { method: 'DELETE' }); }
export function updateTeamMemberRole(teamId: string, userId: string, role: string) { return fetchApi<any>(`/api/v1/teams/${teamId}/members/${userId}`, { method: 'PUT', body: JSON.stringify({ role }) }); }
export function getAvailableTeamMembers(teamId: string) { return fetchApi<any[]>(`/api/v1/teams/${teamId}/available-members`); }
export function assignTeamWorkspace(teamId: string, req: { workspaceId: string; accessLevel?: string; canPlan?: boolean; canApply?: boolean; canDestroy?: boolean; canManageVariables?: boolean; canManageSettings?: boolean; canDelete?: boolean }) { return fetchApi<any>(`/api/v1/teams/${teamId}/workspaces`, { method: 'POST', body: JSON.stringify(req) }); }
export function updateWorkspaceAccess(teamId: string, workspaceId: string, req: Record<string, any>) { return fetchApi<any>(`/api/v1/teams/${teamId}/workspaces/${workspaceId}`, { method: 'PUT', body: JSON.stringify(req) }); }
export function revokeWorkspaceAccess(teamId: string, workspaceId: string) { return fetchApi<void>(`/api/v1/teams/${teamId}/workspaces/${workspaceId}`, { method: 'DELETE' }); }
export function getAvailableWorkspacesForTeam(teamId: string) { return fetchApi<any[]>(`/api/v1/teams/${teamId}/available-workspaces`); }
