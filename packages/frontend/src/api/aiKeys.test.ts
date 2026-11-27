import { describe, it, expect, vi, beforeEach } from 'vitest';

// Mock the low-level HTTP helper so we can assert on paths/options without a network.
const fetchApi = vi.fn();
vi.mock('./http', () => ({ fetchApi: (...args: unknown[]) => fetchApi(...args) }));

import { listAiKeys, saveAiApiKey, deleteAiApiKey } from './ai';
import { getAgentStatus } from './agent';

describe('AI key api', () => {
  beforeEach(() => fetchApi.mockReset());

  it('listAiKeys requests the given scope', async () => {
    fetchApi.mockResolvedValueOnce([{ providerId: 'openai', scope: 'organization', updatedAt: '2026-01-01T00:00:00Z' }]);
    await expect(listAiKeys('organization')).resolves.toHaveLength(1);
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/ai/keys?scope=organization');
  });

  it('saveAiApiKey PUTs the provider, key and scope', async () => {
    fetchApi.mockResolvedValueOnce({ valid: true });
    await saveAiApiKey('claude', 'sk-ant-123', 'organization');
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/ai/keys', {
      method: 'PUT',
      body: JSON.stringify({ provider: 'claude', apiKey: 'sk-ant-123', scope: 'organization' }),
    });
  });

  it('deleteAiApiKey sends DELETE for the provider and scope', async () => {
    fetchApi.mockResolvedValueOnce(undefined);
    await deleteAiApiKey('openai', 'personal');
    expect(fetchApi).toHaveBeenCalledWith('/api/v1/ai/keys/openai?scope=personal', { method: 'DELETE' });
  });

  it('getAgentStatus targets the workspace when one is given', async () => {
    fetchApi.mockResolvedValue({});
    await getAgentStatus();
    expect(fetchApi).toHaveBeenLastCalledWith('/api/v1/agent/status');
    await getAgentStatus('ws 1');
    expect(fetchApi).toHaveBeenLastCalledWith('/api/v1/agent/status?workspaceId=ws%201');
  });
});
