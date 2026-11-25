import { fetchApi } from './http';

/** SSO protocol supported by the platform. */
export type SsoProtocol = 'saml' | 'oidc';

/** Placeholder the backend returns in place of a stored secret (Req 29.1). */
export const REDACTED_SECRET = '********';

/**
 * SSO provider configuration for an organization. Field names match the backend
 * `SsoConfiguration` entity (camelCase JSON). Secret values (`samlCertificate`,
 * `oidcClientSecret`) are returned redacted as {@link REDACTED_SECRET} on GET.
 */
export interface SsoConfigDto {
  id?: string;
  organizationId?: string;
  protocol: SsoProtocol;
  enabled: boolean;
  autoProvisioningEnabled: boolean;
  defaultRole?: string;

  // SAML 2.0 fields
  samlEntityId?: string | null;
  samlSsoUrl?: string | null;
  samlCertificate?: string | null;
  samlEmailAttribute?: string | null;
  samlFirstNameAttribute?: string | null;
  samlLastNameAttribute?: string | null;
  samlGroupsAttribute?: string | null;

  // OIDC fields
  oidcClientId?: string | null;
  oidcClientSecret?: string | null;
  oidcIssuerUrl?: string | null;
  oidcScopes?: string | null;

  createdAt?: string;
  updatedAt?: string;
}

/** An IDP-group-to-team mapping (Req 21.1). */
export interface GroupMappingDto {
  id: string;
  organizationId?: string;
  idpGroupName: string;
  teamId: string;
  createdAt?: string;
  team?: { id: string; name: string } | null;
}

/** Result of a test-connection request to the identity provider (Req 29.3). */
export interface SsoTestResult {
  success: boolean;
  message?: string;
  details?: string[];
}

/**
 * Public SSO availability probe for an organization, used by the login page to
 * decide whether to offer the "Sign in with SSO" button (Req 18.2, 19.2). Reports
 * whether an SSO provider is configured AND enabled, and which protocol it uses.
 */
export interface SsoStatus {
  enabled: boolean;
  protocol: SsoProtocol | null;
}

/** Base URL for building the unauthenticated SSO login-initiation redirect. */
export const API_BASE = (import.meta as any).env?.VITE_API_BASE_URL ?? 'http://localhost:5000';

/**
 * Queries whether SSO is configured and enabled for the given organization slug.
 * This endpoint is public (pre-authentication) and always resolves — an unknown or
 * unconfigured org simply reports `{ enabled: false }`.
 */
export function getSsoStatus(orgSlug: string): Promise<SsoStatus> {
  return fetchApi<SsoStatus>(`/api/v1/auth/sso/status?org=${encodeURIComponent(orgSlug)}`);
}

/**
 * Builds the browser redirect URL that initiates the SAML/OIDC login flow for the
 * organization's configured provider (Req 18.2, 19.2). The browser is navigated here
 * so the backend can 302-redirect to the identity provider.
 */
export function ssoLoginUrl(orgSlug: string): string {
  return `${API_BASE}/api/v1/auth/sso/login?org=${encodeURIComponent(orgSlug)}`;
}

/**
 * Fetches the organization's SSO configuration. Returns `null` when SSO has not
 * been configured yet (the backend responds with 404 in that case).
 */
export async function getSsoConfig(): Promise<SsoConfigDto | null> {
  try {
    return await fetchApi<SsoConfigDto>('/api/v1/sso/configuration');
  } catch (err) {
    const message = err instanceof Error ? err.message : String(err);
    if (message.includes('API 404')) return null;
    throw err;
  }
}

/** Creates or updates the organization's SSO configuration (Req 18.1, 19.1). */
export function updateSsoConfig(config: SsoConfigDto): Promise<SsoConfigDto> {
  return fetchApi<SsoConfigDto>('/api/v1/sso/configuration', {
    method: 'PUT',
    body: JSON.stringify(config),
  });
}

/** Validates an SSO configuration with a test connection to the IDP (Req 29.3). */
export function testSsoConfig(config: SsoConfigDto): Promise<SsoTestResult> {
  return fetchApi<SsoTestResult>('/api/v1/sso/test', {
    method: 'POST',
    body: JSON.stringify(config),
  });
}

/** Lists all IDP-group-to-team mappings for the organization (Req 21.1). */
export function getGroupMappings(): Promise<GroupMappingDto[]> {
  return fetchApi<GroupMappingDto[]>('/api/v1/sso/group-mappings');
}

/** Creates a new IDP-group-to-team mapping (Req 21.1). */
export function createGroupMapping(idpGroupName: string, teamId: string): Promise<GroupMappingDto> {
  return fetchApi<GroupMappingDto>('/api/v1/sso/group-mappings', {
    method: 'POST',
    body: JSON.stringify({ idpGroupName, teamId }),
  });
}

/** Deletes an IDP-group-to-team mapping. */
export function deleteGroupMapping(id: string): Promise<void> {
  return fetchApi<void>(`/api/v1/sso/group-mappings/${id}`, { method: 'DELETE' });
}
