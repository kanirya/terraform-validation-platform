/**
 * Feature: vscode-grade-editor
 * Validates: Requirements 1.2, 1.6, 1.10, 1.11
 *
 * Example tests for the language-client wiring, focused on the DiagnosticsStore seam:
 * the `terraform-ls` language client applies `publishDiagnostics` to Monaco as *markers*
 * (Requirement 1.6); this store mirrors exactly those markers (including clears) and re-exposes
 * them to the Problems panel. These tests drive the store with a fake monaco whose
 * `getModelMarkers()` / `onDidChangeMarkers()` stand in for the real editor, so the pure
 * marker->diagnostic mapping, ordering, severity normalization, and counts are verified without a
 * DOM or a real language server.
 */

import { describe, it, expect, vi } from 'vitest';
import type { Monaco } from '@monaco-editor/react';
import {
  DiagnosticsStore,
  countDiagnosticsBySeverity,
} from './DiagnosticsStore';

// Monaco MarkerSeverity numeric values: Hint = 1, Info = 2, Warning = 4, Error = 8.
const SEV = { hint: 1, info: 2, warning: 4, error: 8 } as const;

interface FakeMarker {
  resource: { toString: () => string; path: string };
  severity: number;
  message: string;
  source?: string;
  startLineNumber: number;
  startColumn: number;
  endLineNumber: number;
  endColumn: number;
}

function marker(over: Partial<FakeMarker> & { uri?: string; path?: string } = {}): FakeMarker {
  const path = over.path ?? '/workspace/main.tf';
  const uri = over.uri ?? `file://${path}`;
  const startLineNumber = over.startLineNumber ?? 1;
  const startColumn = over.startColumn ?? 1;
  return {
    resource: { toString: () => uri, path },
    severity: over.severity ?? SEV.error,
    message: over.message ?? 'something is wrong',
    source: over.source,
    startLineNumber,
    startColumn,
    endLineNumber: over.endLineNumber ?? startLineNumber,
    endColumn: over.endColumn ?? startColumn + 1,
  };
}

/**
 * Build a fake monaco whose marker set the test can mutate. `fire()` invokes the registered
 * `onDidChangeMarkers` listener, emulating the language client publishing new diagnostics.
 */
function fakeMonaco(initial: FakeMarker[] = []) {
  let markers = initial;
  let listener: (() => void) | null = null;
  const dispose = vi.fn();
  const monaco = {
    editor: {
      onDidChangeMarkers: (cb: () => void) => {
        listener = cb;
        return { dispose };
      },
      getModelMarkers: () => markers,
    },
  } as unknown as Monaco;
  return {
    monaco,
    dispose,
    setMarkers(next: FakeMarker[]) {
      markers = next;
    },
    fire() {
      listener?.();
    },
  };
}

describe('DiagnosticsStore marker mirroring (Requirement 1.6)', () => {
  it('maps Monaco markers into diagnostics on attach, normalizing severity and aliasing line/column', () => {
    const store = new DiagnosticsStore();
    const m = fakeMonaco([
      marker({ severity: SEV.error, message: 'err', startLineNumber: 4, startColumn: 7 }),
    ]);

    store.attachMonaco(m.monaco);

    const snap = store.getSnapshot();
    expect(snap).toHaveLength(1);
    expect(snap[0]).toMatchObject({
      uri: 'file:///workspace/main.tf',
      path: '/workspace/main.tf',
      severity: 'error',
      message: 'err',
      // line/column are 1-based aliases of the marker's start position
      line: 4,
      column: 7,
      startLineNumber: 4,
      startColumn: 7,
    });
  });

  it('normalizes every Monaco MarkerSeverity to its diagnostic severity', () => {
    const store = new DiagnosticsStore();
    const m = fakeMonaco([
      marker({ path: '/workspace/a.tf', severity: SEV.error }),
      marker({ path: '/workspace/b.tf', severity: SEV.warning }),
      marker({ path: '/workspace/c.tf', severity: SEV.info }),
      marker({ path: '/workspace/d.tf', severity: SEV.hint }),
    ]);

    store.attachMonaco(m.monaco);

    expect(store.getSnapshot().map((d) => d.severity)).toEqual([
      'error',
      'warning',
      'info',
      'hint',
    ]);
  });

  it('surfaces exactly what the language server published, reflecting later publishes (including clears)', () => {
    const store = new DiagnosticsStore();
    const listener = vi.fn();
    const m = fakeMonaco([marker({ message: 'first' })]);

    store.attachMonaco(m.monaco);
    store.subscribe(listener);
    expect(store.getSnapshot()).toHaveLength(1);

    // Language client publishes a new diagnostic set.
    m.setMarkers([
      marker({ path: '/workspace/a.tf', message: 'x' }),
      marker({ path: '/workspace/b.tf', message: 'y' }),
    ]);
    m.fire();
    expect(listener).toHaveBeenCalledTimes(1);
    expect(store.getSnapshot().map((d) => d.message)).toEqual(['x', 'y']);

    // Language client clears diagnostics — the store reflects the empty set.
    m.setMarkers([]);
    m.fire();
    expect(store.getSnapshot()).toHaveLength(0);
  });

  it('keeps the snapshot reference stable when the marker set does not change', () => {
    const store = new DiagnosticsStore();
    const m = fakeMonaco([marker({ message: 'stable' })]);
    store.attachMonaco(m.monaco);

    const first = store.getSnapshot();
    m.fire(); // same markers -> no new snapshot
    expect(store.getSnapshot()).toBe(first);
  });

  it('detaching disposes the marker listener and clears the mirrored diagnostics', () => {
    const store = new DiagnosticsStore();
    const m = fakeMonaco([marker()]);
    const detach = store.attachMonaco(m.monaco);
    expect(store.getSnapshot()).toHaveLength(1);

    detach();
    expect(m.dispose).toHaveBeenCalledTimes(1);
    expect(store.getSnapshot()).toHaveLength(0);
  });

  it('reference-counts attach so shared monaco instances register a single listener', () => {
    const store = new DiagnosticsStore();
    const m = fakeMonaco([marker()]);

    const detach1 = store.attachMonaco(m.monaco);
    const detach2 = store.attachMonaco(m.monaco);

    detach1();
    // Still one attachment alive -> listener not disposed, diagnostics still present.
    expect(m.dispose).not.toHaveBeenCalled();
    expect(store.getSnapshot()).toHaveLength(1);

    detach2();
    expect(m.dispose).toHaveBeenCalledTimes(1);
    expect(store.getSnapshot()).toHaveLength(0);
  });

  it('per-severity counts of mirrored diagnostics sum to the total', () => {
    const store = new DiagnosticsStore();
    const m = fakeMonaco([
      marker({ path: '/workspace/a.tf', severity: SEV.error }),
      marker({ path: '/workspace/a.tf', severity: SEV.warning, startColumn: 3 }),
      marker({ path: '/workspace/b.tf', severity: SEV.error }),
      marker({ path: '/workspace/c.tf', severity: SEV.info }),
    ]);
    store.attachMonaco(m.monaco);

    const counts = countDiagnosticsBySeverity(store.getSnapshot());
    expect(counts).toEqual({ error: 2, warning: 1, info: 1, hint: 0, total: 4 });
    expect(counts.error + counts.warning + counts.info + counts.hint).toBe(counts.total);
  });
});
