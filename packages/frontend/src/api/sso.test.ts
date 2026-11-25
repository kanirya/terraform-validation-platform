import { describe, it, expect, vi, beforeEach } from 'vitest';

// Mock the low-level HTTP helper so we can assert on paths/options without a network.
const fetchApi = vi.fn();
vi.mock('./http', () => ({ fetchApi: (...args: unknown[]) => fetchApi(...args) }));

import {
  getSsoConfig,
  updateSsoConfig,
  testSsoConfig,
  createGroupMapping,
  deleteGroupMapping,
  getSsoStatus,
  ssoLoginUrl,
  REDACTED_SECRET,
  type SsoConfigDto,
} from './sso';

const baseConfig: SsoConfigDto = { protocol: 'oidc', enabled: true, autoProvisioningEnabled: true };

describe('sso api module', () => {
  beforeEach(() => fetchApi.mockReset());

  it('getSsoConfig returns null when SSO is not configured (404)', async () => {
    fetchApi.mockRejectedValueOnce(new Error('API 404: SSO is not configured for this organization'));
    await expect(getSsoConfig()).resolves.toBeNull();
  });

  it('getSsoConfig rethrows non-404 errors', async () => {
    fetchApi.mockRejectedValueOnce(new Error('API 500: server error'));
    await expect(getSsoConfig()).rejects.toThrow(/500/);
  });

  it('getSsoConfig returns the configuration when present', async () => {
    fetchApi.mockResolvedValueOnce(baseConfig);
    await expect(getSsoConfig()).resolves.toEqual(baseConfig);
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/sso/configuration');
  });

  it('updateSsoConfig issues a PUT with the serialized config', async () => {
    fetchApi.mockResolvedValueOnce(baseConfig);
    await updateSsoConfig(baseConfig);
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/sso/configuration', {
      method: 'PUT',
      body: JSON.stringify(baseConfig),
    });
  });

  it('testSsoConfig POSTs the config to the test endpoint', async () => {
    fetchApi.mockResolvedValueOnce({ success: true });
    await testSsoConfig(baseConfig);
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/sso/test', {
      method: 'POST',
      body: JSON.stringify(baseConfig),
    });
  });

  it('createGroupMapping sends the backend field name idpGroupName', async () => {
    fetchApi.mockResolvedValueOnce({ id: '1', idpGroupName: 'engineering', teamId: 'team-1' });
    await createGroupMapping('engineering', 'team-1');
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/sso/group-mappings', {
      method: 'POST',
      body: JSON.stringify({ idpGroupName: 'engineering', teamId: 'team-1' }),
    });
  });

  it('deleteGroupMapping targets the mapping id', async () => {
    fetchApi.mockResolvedValueOnce(undefined);
    await deleteGroupMapping('abc-123');
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/sso/group-mappings/abc-123', { method: 'DELETE' });
  });

  it('exposes the redaction placeholder used by the backend', () => {
    expect(REDACTED_SECRET).toBe('********');
  });

  it('getSsoStatus queries the public status endpoint with the org slug', async () => {
    fetchApi.mockResolvedValueOnce({ enabled: true, protocol: 'oidc' });
    await expect(getSsoStatus('acme-corp')).resolves.toEqual({ enabled: true, protocol: 'oidc' });
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/auth/sso/status?org=acme-corp');
  });

  it('getSsoStatus url-encodes the org slug', async () => {
    fetchApi.mockResolvedValueOnce({ enabled: false, protocol: null });
    await getSsoStatus('a b&c');
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/auth/sso/status?org=a%20b%26c');
  });

  it('ssoLoginUrl builds an absolute login-initiation url with the encoded slug', () => {
    expect(ssoLoginUrl('acme-corp')).toMatch(/\/api\/v1\/auth\/sso\/login\?org=acme-corp$/);
    expect(ssoLoginUrl('a b')).toMatch(/org=a%20b$/);
  });
});
