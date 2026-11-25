// @vitest-environment jsdom
//
// Feature: vscode-grade-editor
// Validates: Requirements 9.1, 9.2, 11.1
//
// Example tests for the resizable/persistent layout manager:
//   - (9.1, 9.2) The IDE uses the `allotment` layout manager for resizable panes, and a drag
//     resizes panels. Mounting `IDE.tsx` in jsdom is impractical because it pulls in Monaco and the
//     LSP language client, so — as noted in the task — we assert the `allotment` wiring via a source
//     guard over `IDE.tsx`: it imports `Allotment`/`Allotment.Pane`, renders them, and persists the
//     dragged sizes through the SettingsProvider's `updateLayout` on `onDragEnd`.
//   - (9.4/9.3 supporting 9.2) The layout size-map round-trips through the real `SettingsProvider`:
//     `updateLayout({ sidebar: N })` is readable back as `layout.sidebar === N` and is persisted via
//     PUT /editor-settings, which is exactly the state the `onDragEnd` handler drives.
//
// Limitation: because the full IDE is not mounted, the physical drag gesture itself is verified
// through allotment's own `onDragEnd(sizes)` contract (source guard) plus the SettingsProvider
// round-trip that the handler performs, not by simulating a pointer drag on a rendered divider.

import React from 'react';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, it, expect, afterEach, beforeEach, vi } from 'vitest';
import { render, screen, cleanup, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type { EditorSettings } from '../../../api/editor';

const getEditorSettings = vi.fn<() => Promise<EditorSettings>>();
const updateEditorSettings = vi.fn<(s: EditorSettings) => Promise<EditorSettings>>();

vi.mock('../../../api/editor', () => ({
  getEditorSettings: () => getEditorSettings(),
  updateEditorSettings: (s: EditorSettings) => updateEditorSettings(s),
}));

import { SettingsProvider, useEditorSettings } from './SettingsProvider';
import { DEFAULT_EDITOR_SETTINGS } from './editorSettings';

function defaultsResponse(): EditorSettings {
  return { ...DEFAULT_EDITOR_SETTINGS, layout: { ...DEFAULT_EDITOR_SETTINGS.layout } };
}

/**
 * IDE.tsx source, read for the source-guard checks. Resolved from the vitest working directory
 * (the `packages/frontend` package root) rather than `import.meta.url`, since the jsdom test
 * environment does not expose a `file:` URL for the module.
 */
const IDE_PATH = resolve(process.cwd(), 'src/components/workspace/code-editor/IDE.tsx');
const ideSource = readFileSync(IDE_PATH, 'utf8');

/* ───────────────────────────── Layout round-trip harness ───────────────────────────── */

// A harness that reflects the persisted layout map and exposes buttons that call `updateLayout`
// exactly as IDE.tsx's `onDragEnd` handlers do (sidebar width / bottom-panel height).
const LayoutHarness: React.FC = () => {
  const { layout, updateLayout } = useEditorSettings();
  return (
    <div>
      <output data-testid="sidebar">{layout.sidebar ?? 'unset'}</output>
      <output data-testid="bottomPanel">{layout.bottomPanel ?? 'unset'}</output>
      <button type="button" onClick={() => updateLayout({ ...layout, sidebar: 320 })}>
        Drag sidebar
      </button>
      <button type="button" onClick={() => updateLayout({ ...layout, bottomPanel: 180 })}>
        Drag bottom panel
      </button>
    </div>
  );
};

function renderHarness() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <SettingsProvider>
        <LayoutHarness />
      </SettingsProvider>
    </QueryClientProvider>
  );
}

beforeEach(() => {
  getEditorSettings.mockReset();
  updateEditorSettings.mockReset();
  localStorage.clear();
  getEditorSettings.mockResolvedValue(defaultsResponse());
  updateEditorSettings.mockImplementation((s) => Promise.resolve(s));
});

afterEach(() => {
  cleanup();
});

describe('IDE layout uses the allotment layout manager (Requirements 9.1, 9.2)', () => {
  it('imports the allotment layout manager and its Pane component', () => {
    expect(ideSource).toMatch(/import\s*\{[^}]*\bAllotment\b[^}]*\}\s*from\s*['"]allotment['"]/);
    // The default allotment stylesheet is imported so the resizable panes render correctly.
    expect(ideSource).toMatch(/allotment\/dist\/style\.css/);
  });

  it('renders Allotment panes for the resizable regions', () => {
    expect(ideSource).toMatch(/<Allotment\b/);
    expect(ideSource).toMatch(/<Allotment\.Pane\b/);
    // A vertical split is used for the editor-over-bottom-panel region.
    expect(ideSource).toMatch(/<Allotment\s+vertical/);
  });

  it('resizes panels via allotment drag and persists the dragged sizes on onDragEnd', () => {
    // The drag gesture is wired to allotment's onDragEnd, which forwards the new size array to the
    // layout persistence handlers (Requirement 9.2 -> 9.3).
    expect(ideSource).toMatch(/onDragEnd=\{handleSidebarDragEnd\}/);
    expect(ideSource).toMatch(/onDragEnd=\{handleBottomDragEnd\}/);
    // Those handlers persist the resulting sizes through the SettingsProvider's updateLayout.
    expect(ideSource).toMatch(/handleSidebarDragEnd[\s\S]*?updateLayout\(/);
    expect(ideSource).toMatch(/handleBottomDragEnd[\s\S]*?updateLayout\(/);
  });

  it('restores persisted pane sizes from the SettingsProvider layout map', () => {
    // preferredSize is seeded from the restored layout values so a returning user keeps their sizes.
    expect(ideSource).toMatch(/preferredSize=\{restoredSidebarWidth\.current\}/);
    expect(ideSource).toMatch(/layout\[SIDEBAR_LAYOUT_KEY\]/);
    expect(ideSource).toMatch(/layout\[BOTTOM_PANEL_LAYOUT_KEY\]/);
  });
});

describe('Layout size map round-trips through the SettingsProvider (Requirement 9.2 support)', () => {
  it('starts with no persisted pane sizes (documented default layout)', async () => {
    renderHarness();
    await waitFor(() => expect(getEditorSettings).toHaveBeenCalled());
    expect(screen.getByTestId('sidebar')).toHaveTextContent('unset');
    expect(screen.getByTestId('bottomPanel')).toHaveTextContent('unset');
  });

  it('updateLayout persists a dragged sidebar width and reads it back', async () => {
    const user = (await import('@testing-library/user-event')).default.setup();
    renderHarness();
    await waitFor(() => expect(getEditorSettings).toHaveBeenCalled());

    await user.click(screen.getByRole('button', { name: 'Drag sidebar' }));

    await waitFor(() => expect(screen.getByTestId('sidebar')).toHaveTextContent('320'));
    await waitFor(() =>
      expect(updateEditorSettings).toHaveBeenCalledWith(
        expect.objectContaining({ layout: expect.objectContaining({ sidebar: 320 }) })
      )
    );
  });

  it('persists independent pane sizes without clobbering each other', async () => {
    const user = (await import('@testing-library/user-event')).default.setup();
    renderHarness();
    await waitFor(() => expect(getEditorSettings).toHaveBeenCalled());

    await user.click(screen.getByRole('button', { name: 'Drag sidebar' }));
    await waitFor(() => expect(screen.getByTestId('sidebar')).toHaveTextContent('320'));

    await user.click(screen.getByRole('button', { name: 'Drag bottom panel' }));

    await waitFor(() => {
      expect(screen.getByTestId('sidebar')).toHaveTextContent('320');
      expect(screen.getByTestId('bottomPanel')).toHaveTextContent('180');
    });
    await waitFor(() =>
      expect(updateEditorSettings).toHaveBeenLastCalledWith(
        expect.objectContaining({
          layout: expect.objectContaining({ sidebar: 320, bottomPanel: 180 }),
        })
      )
    );
  });
});
