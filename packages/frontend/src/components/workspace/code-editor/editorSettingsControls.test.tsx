// @vitest-environment jsdom
//
// Feature: vscode-grade-editor
// Validates: Requirements 9.1, 9.2, 11.1
//
// Example tests for the editor settings controls (Requirement 11.1): the Editor Settings surface
// lets the user configure theme / fontSize / tabSize / keymap, and those choices flow through the
// `SettingsProvider` into the `editorSettingsToMonacoOptions` mapping that MonacoEditor consumes.
//
// Rather than mount the full `IDE.tsx` (which pulls in Monaco and is heavy under jsdom), these
// tests render a focused harness: a real `SettingsProvider` wrapping a minimal settings form built
// on `useEditorSettings().updateSettings`. The harness renders the derived `monacoOptions` so we
// can assert that changing each control updates the corresponding Monaco option. The layout
// round-trip and `allotment` usage (Requirements 9.1, 9.2) are covered in `layoutPersistence.test.tsx`.

import React from 'react';
import { describe, it, expect, afterEach, beforeEach, vi } from 'vitest';
import { render, screen, cleanup, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import '@testing-library/jest-dom/vitest';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { EditorSettings } from '../../../api/editor';

// The SettingsProvider talks to the editor-settings HTTP API on mount and on every change. Mock
// that client so the tests exercise pure settings/state behavior without real network I/O.
const getEditorSettings = vi.fn<() => Promise<EditorSettings>>();
const updateEditorSettings = vi.fn<(s: EditorSettings) => Promise<EditorSettings>>();

vi.mock('../../../api/editor', () => ({
  // `getEditorSettings` / `updateEditorSettings` are the only runtime exports SettingsProvider uses.
  getEditorSettings: () => getEditorSettings(),
  updateEditorSettings: (s: EditorSettings) => updateEditorSettings(s),
}));

import { SettingsProvider, useEditorSettings } from './SettingsProvider';
import { DEFAULT_EDITOR_SETTINGS, EDITOR_KEYMAPS } from './editorSettings';

/** A documented-defaults response, freshly cloned per test so mutation can't leak between cases. */
function defaultsResponse(): EditorSettings {
  return { ...DEFAULT_EDITOR_SETTINGS, layout: { ...DEFAULT_EDITOR_SETTINGS.layout } };
}

/**
 * Minimal Editor Settings form driven entirely by `useEditorSettings`. Mirrors the controls in the
 * IDE's Editor Settings dialog (theme select, fontSize/tabSize number inputs, keymap select) and
 * echoes the derived Monaco options so assertions can read them from the DOM.
 */
const SettingsForm: React.FC = () => {
  const { settings, monacoOptions, updateSettings, isLoading } = useEditorSettings();
  return (
    <form>
      <label>
        Theme
        <select
          aria-label="Theme"
          value={settings.theme}
          onChange={(e) => updateSettings({ theme: e.target.value })}
        >
          <option value="terraform-dark">Terraform Dark</option>
          <option value="vs-dark">Dark (Visual Studio)</option>
          <option value="vs">Light (Visual Studio)</option>
          <option value="hc-black">High Contrast Dark</option>
        </select>
      </label>
      <label>
        Font Size
        <input
          aria-label="Font Size"
          type="number"
          value={settings.fontSize}
          onChange={(e) => updateSettings({ fontSize: Number(e.target.value) })}
        />
      </label>
      <label>
        Tab Size
        <input
          aria-label="Tab Size"
          type="number"
          value={settings.tabSize}
          onChange={(e) => updateSettings({ tabSize: Number(e.target.value) })}
        />
      </label>
      <label>
        Keymap
        <select
          aria-label="Keymap"
          value={settings.keymap}
          onChange={(e) => updateSettings({ keymap: e.target.value })}
        >
          {EDITOR_KEYMAPS.map((k) => (
            <option key={k} value={k}>
              {k}
            </option>
          ))}
        </select>
      </label>

      {/* Derived Monaco options — what MonacoEditor actually applies (Requirement 11.2). */}
      <output data-testid="mo-theme">{monacoOptions.theme}</output>
      <output data-testid="mo-fontSize">{monacoOptions.fontSize}</output>
      <output data-testid="mo-tabSize">{monacoOptions.tabSize}</output>
      <output data-testid="mo-keymap">{monacoOptions.keymap}</output>
      <output data-testid="loading">{String(isLoading)}</output>
    </form>
  );
};

function renderForm() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <SettingsProvider>
        <SettingsForm />
      </SettingsProvider>
    </QueryClientProvider>
  );
}

beforeEach(() => {
  getEditorSettings.mockReset();
  updateEditorSettings.mockReset();
  localStorage.clear();
  // Default: server returns documented defaults; PUT echoes back whatever it was given.
  getEditorSettings.mockResolvedValue(defaultsResponse());
  updateEditorSettings.mockImplementation((s) => Promise.resolve(s));
});

afterEach(() => {
  cleanup();
});

describe('Editor settings controls (Requirement 11.1)', () => {
  it('starts from the documented defaults loaded via GET /editor-settings', async () => {
    renderForm();

    await waitFor(() => expect(screen.getByTestId('loading')).toHaveTextContent('false'));

    expect(screen.getByTestId('mo-theme')).toHaveTextContent(DEFAULT_EDITOR_SETTINGS.theme);
    expect(screen.getByTestId('mo-fontSize')).toHaveTextContent(String(DEFAULT_EDITOR_SETTINGS.fontSize));
    expect(screen.getByTestId('mo-tabSize')).toHaveTextContent(String(DEFAULT_EDITOR_SETTINGS.tabSize));
    expect(screen.getByTestId('mo-keymap')).toHaveTextContent(DEFAULT_EDITOR_SETTINGS.keymap);
    expect(getEditorSettings).toHaveBeenCalledTimes(1);
  });

  it('configuring the theme updates the Monaco theme option and persists it', async () => {
    const user = userEvent.setup();
    renderForm();
    await waitFor(() => expect(screen.getByTestId('loading')).toHaveTextContent('false'));

    await user.selectOptions(screen.getByLabelText('Theme'), 'vs-dark');

    expect(screen.getByTestId('mo-theme')).toHaveTextContent('vs-dark');
    await waitFor(() =>
      expect(updateEditorSettings).toHaveBeenCalledWith(expect.objectContaining({ theme: 'vs-dark' }))
    );
  });

  it('configuring the font size updates the Monaco fontSize option', async () => {
    const user = userEvent.setup();
    renderForm();
    await waitFor(() => expect(screen.getByTestId('loading')).toHaveTextContent('false'));

    const input = screen.getByLabelText('Font Size');
    await user.clear(input);
    await user.type(input, '20');

    await waitFor(() => expect(screen.getByTestId('mo-fontSize')).toHaveTextContent('20'));
    await waitFor(() =>
      expect(updateEditorSettings).toHaveBeenCalledWith(expect.objectContaining({ fontSize: 20 }))
    );
  });

  it('configuring the tab size updates the Monaco tabSize option', async () => {
    const user = userEvent.setup();
    renderForm();
    await waitFor(() => expect(screen.getByTestId('loading')).toHaveTextContent('false'));

    const input = screen.getByLabelText('Tab Size');
    await user.clear(input);
    await user.type(input, '4');

    await waitFor(() => expect(screen.getByTestId('mo-tabSize')).toHaveTextContent('4'));
    await waitFor(() =>
      expect(updateEditorSettings).toHaveBeenCalledWith(expect.objectContaining({ tabSize: 4 }))
    );
  });

  it('configuring the keymap updates the active keymap and persists it', async () => {
    const user = userEvent.setup();
    renderForm();
    await waitFor(() => expect(screen.getByTestId('loading')).toHaveTextContent('false'));

    await user.selectOptions(screen.getByLabelText('Keymap'), 'vim');

    expect(screen.getByTestId('mo-keymap')).toHaveTextContent('vim');
    await waitFor(() =>
      expect(updateEditorSettings).toHaveBeenCalledWith(expect.objectContaining({ keymap: 'vim' }))
    );
  });

  it('applies each configurable field independently without disturbing the others', async () => {
    const user = userEvent.setup();
    renderForm();
    await waitFor(() => expect(screen.getByTestId('loading')).toHaveTextContent('false'));

    await user.selectOptions(screen.getByLabelText('Theme'), 'hc-black');
    const tab = screen.getByLabelText('Tab Size');
    await user.clear(tab);
    await user.type(tab, '8');
    await user.selectOptions(screen.getByLabelText('Keymap'), 'emacs');

    await waitFor(() => {
      expect(screen.getByTestId('mo-theme')).toHaveTextContent('hc-black');
      expect(screen.getByTestId('mo-tabSize')).toHaveTextContent('8');
      expect(screen.getByTestId('mo-keymap')).toHaveTextContent('emacs');
      // Font size was never touched, so it stays at the documented default.
      expect(screen.getByTestId('mo-fontSize')).toHaveTextContent(String(DEFAULT_EDITOR_SETTINGS.fontSize));
    });
  });
});
