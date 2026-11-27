// @vitest-environment jsdom
//
// The AI key list: saved/not-set status without key text, Save/Replace, Remove with a confirmation,
// a read-only mode for non-admins, and the provider's rejection message.

import React from 'react';
import { describe, it, expect, afterEach, beforeEach, vi } from 'vitest';
import { render, screen, cleanup, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom/vitest';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { AiKeyStatus } from '../../api/ai';

const listAiKeys = vi.fn<(scope: string) => Promise<AiKeyStatus[]>>();
const saveAiApiKey = vi.fn<(provider: string, apiKey: string, scope: string) => Promise<{ valid: boolean }>>();
const deleteAiApiKey = vi.fn<(provider: string, scope: string) => Promise<void>>();

vi.mock('../../api/ai', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../../api/ai')>()),
  listAiKeys: (scope: string) => listAiKeys(scope),
  saveAiApiKey: (provider: string, apiKey: string, scope: string) => saveAiApiKey(provider, apiKey, scope),
  deleteAiApiKey: (provider: string, scope: string) => deleteAiApiKey(provider, scope),
}));

import AiKeyManager from './AiKeyManager';

const SAVED: AiKeyStatus[] = [{ providerId: 'openai', scope: 'organization', updatedAt: '2026-11-01T10:00:00Z' }];

function renderManager(props: React.ComponentProps<typeof AiKeyManager>) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <AiKeyManager {...props} />
    </QueryClientProvider>,
  );
}

describe('AiKeyManager', () => {
  beforeEach(() => {
    listAiKeys.mockReset().mockResolvedValue(SAVED);
    saveAiApiKey.mockReset().mockResolvedValue({ valid: true });
    deleteAiApiKey.mockReset().mockResolvedValue(undefined);
  });
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it('shows which providers have a saved key, without any key text', async () => {
    renderManager({ scope: 'organization' });

    const openai = screen.getByRole('group', { name: 'OpenAI GPT' });
    await waitFor(() => expect(within(openai).getByText(/Saved · updated/)).toBeInTheDocument());
    expect(within(screen.getByRole('group', { name: 'Anthropic Claude' })).getByText('Not set')).toBeInTheDocument();
    expect(listAiKeys).toHaveBeenCalledWith('organization');
    expect(document.body.textContent).not.toMatch(/sk-/);
  });

  it('saves a key, clears the input and reloads the status', async () => {
    const user = userEvent.setup();
    renderManager({ scope: 'organization' });
    const claude = screen.getByRole('group', { name: 'Anthropic Claude' });
    await waitFor(() => expect(within(claude).getByText('Not set')).toBeInTheDocument());

    const input = within(claude).getByLabelText('Anthropic Claude API key');
    await user.type(input, 'sk-ant-new');
    await user.click(within(claude).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(within(claude).getByText(/Key validated and saved/)).toBeInTheDocument());
    expect(saveAiApiKey).toHaveBeenCalledWith('claude', 'sk-ant-new', 'organization');
    expect(input).toHaveValue('');
    await waitFor(() => expect(listAiKeys).toHaveBeenCalledTimes(2));
  });

  it('offers Replace for a provider whose key is saved', async () => {
    renderManager({ scope: 'organization' });
    const openai = screen.getByRole('group', { name: 'OpenAI GPT' });

    expect(await within(openai).findByRole('button', { name: 'Replace' })).toBeInTheDocument();
  });

  it('removes a saved key only after confirmation', async () => {
    const user = userEvent.setup();
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true);
    renderManager({ scope: 'organization' });
    const remove = await screen.findByRole('button', { name: 'Remove OpenAI GPT key' });

    await user.click(remove);
    expect(deleteAiApiKey).not.toHaveBeenCalled();

    await user.click(remove);
    expect(confirm).toHaveBeenCalledTimes(2);
    await waitFor(() => expect(deleteAiApiKey).toHaveBeenCalledWith('openai', 'organization'));
    expect(await screen.findByText(/Key removed/)).toBeInTheDocument();
  });

  it('shows only the status when not editable', async () => {
    renderManager({ scope: 'organization', editable: false });

    await waitFor(() => expect(screen.getByText(/Saved · updated/)).toBeInTheDocument());
    expect(screen.queryAllByRole('textbox')).toHaveLength(0);
    expect(document.querySelectorAll('input')).toHaveLength(0);
    expect(screen.queryAllByRole('button')).toHaveLength(0);
  });

  it('shows the rejection message when the provider refuses the key', async () => {
    saveAiApiKey.mockResolvedValueOnce({ valid: false });
    const user = userEvent.setup();
    renderManager({ scope: 'personal' });
    const gemini = screen.getByRole('group', { name: 'Google Gemini' });

    await user.type(within(gemini).getByLabelText('Google Gemini API key'), 'bad-key');
    await user.click(within(gemini).getByRole('button', { name: 'Save' }));

    expect(await within(gemini).findByText(/Key rejected by the provider/)).toBeInTheDocument();
    expect(saveAiApiKey).toHaveBeenCalledWith('gemini', 'bad-key', 'personal');
  });
});
