import { fetchApi } from './http';

export interface AuthUser { id: string; email: string; fullName: string; avatarUrl?: string; }
export interface AuthResponse { token: string; user: AuthUser; organizations?: { id: string; name: string; slug: string; role: string }[]; }

export function register(email: string, password: string, fullName: string) { return fetchApi<AuthResponse>('/api/v1/auth/register', { method: 'POST', body: JSON.stringify({ email, password, fullName }) }); }
export function login(email: string, password: string) { return fetchApi<AuthResponse>('/api/v1/auth/login', { method: 'POST', body: JSON.stringify({ email, password }) }); }
export function getMe() { return fetchApi<{ user: AuthUser; organizations: { id: string; name: string; slug: string; role: string }[] }>('/api/v1/auth/me'); }
export function getMyAccess() { return fetchApi<any>('/api/v1/auth/my-access'); }

// Re-export MyAccessSummary-compatible type alias from organizations
export type { MyAccessSummary } from './organizations';

// API Tokens
export interface ApiTokenDto { id: string; name: string; tokenPrefix: string; scope: string; tokenType: string; expiresAt?: string; createdAt: string; lastUsedAt?: string; isRevoked: boolean; rawToken?: string; }
export function listApiTokens() { return fetchApi<ApiTokenDto[]>('/api/v1/tokens'); }
export function createApiToken(req: { name: string; scope?: string; tokenType?: string; organizationId?: string; workspaceId?: string; expiresInDays?: number }) { return fetchApi<ApiTokenDto>('/api/v1/tokens', { method: 'POST', body: JSON.stringify(req) }); }
export function revokeApiToken(tokenId: string) { return fetchApi<void>(`/api/v1/tokens/${tokenId}`, { method: 'DELETE' }); }
