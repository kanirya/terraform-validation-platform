import { fetchApi } from './http';

export interface OrgMember { userId: string; email: string; fullName: string; isActive: boolean; role: string; joinedAt: string; teams: { id: string; name: string; role: string }[]; }
export interface InvitationDto { id: string; email: string; role: string; status: string; createdAt: string; expiresAt: string; inviteCode?: string; inviteUrl?: string; }
export interface AuditLogEntry { id: string; action: string; actorId: string; actorName: string; targetUserId?: string; targetUserName?: string; teamId?: string; teamName?: string; workspaceId?: string; workspaceName?: string; details?: string; timestamp: string; }
export interface AuditLogParams { action?: string; userId?: string; teamId?: string; workspaceId?: string; from?: string; to?: string; page?: number; pageSize?: number; }
export interface AuditLogResponse { items: AuditLogEntry[]; total: number; page: number; pageSize: number; }
export interface EffectiveAccessSummary { isOrgAdmin: boolean; workspaces: any[]; }
export interface MyAccessSummary { isOrgAdmin: boolean; teams: { teamId: string; teamName: string; role: string }[]; workspaces: any[]; }

export function listOrgMembers(orgId: string) { return fetchApi<OrgMember[]>(`/api/v1/organizations/${orgId}/members`); }
export function addOrgMember(orgId: string, req: { email: string; password?: string; fullName?: string; role?: string }) { return fetchApi<any>(`/api/v1/organizations/${orgId}/members`, { method: 'POST', body: JSON.stringify(req) }); }
export function updateMemberRole(orgId: string, userId: string, role: string) { return fetchApi<any>(`/api/v1/organizations/${orgId}/members/${userId}`, { method: 'PUT', body: JSON.stringify({ role }) }); }
export function deactivateMember(orgId: string, userId: string) { return fetchApi<void>(`/api/v1/organizations/${orgId}/members/${userId}`, { method: 'DELETE' }); }
export function activateMember(orgId: string, userId: string) { return fetchApi<void>(`/api/v1/organizations/${orgId}/members/${userId}/activate`, { method: 'PUT' }); }
export function getUserEffectiveAccess(orgId: string, userId: string) { return fetchApi<any>(`/api/v1/organizations/${orgId}/members/${userId}/effective-access`); }
export function listInvitations(orgId: string) { return fetchApi<InvitationDto[]>(`/api/v1/invitations?orgId=${orgId}`); }
export function sendInvitation(req: { organizationId: string; email: string; role?: string; teamId?: string }) { return fetchApi<InvitationDto>('/api/v1/invitations', { method: 'POST', body: JSON.stringify(req) }); }
export function acceptInvitation(inviteCode: string, password?: string, fullName?: string) { return fetchApi<any>('/api/v1/invitations/accept', { method: 'POST', body: JSON.stringify({ inviteCode, password, fullName }) }); }
export function revokeInvitation(inviteId: string) { return fetchApi<void>(`/api/v1/invitations/${inviteId}`, { method: 'DELETE' }); }

export function getAuditLog(orgId: string, params?: { action?: string; userId?: string; teamId?: string; workspaceId?: string; from?: string; to?: string; page?: number; pageSize?: number }) {
  const qs = new URLSearchParams();
  Object.entries(params ?? {}).forEach(([k, v]) => { if (v) qs.set(k, String(v)); });
  const q = qs.toString();
  return fetchApi<any>(`/api/v1/organizations/${orgId}/audit-log${q ? `?${q}` : ''}`);
}
