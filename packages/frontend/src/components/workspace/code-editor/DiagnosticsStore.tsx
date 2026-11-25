/**
 * DiagnosticsStore — app-level surface for LSP diagnostics.
 *
 * The `terraform-ls` language client (see lspClient.ts / MonacoEditor.tsx) already applies
 * `textDocument/publishDiagnostics` to Monaco as editor *markers* (Requirement 1.6). This module
 * captures exactly those markers and re-exposes them as a plain, framework-friendly list that the
 * Problems panel (task 16.1) can subscribe to (Requirement 2.2) without knowing anything about
 * Monaco internals.
 *
 * Implementation:
 *   - A tiny external store (`subscribe` / `getSnapshot`) that mirrors Monaco's marker set.
 *   - It hooks `monaco.editor.onDidChangeMarkers` and re-reads `monaco.editor.getModelMarkers`
 *     on every change, mapping each marker to a stable `{ uri, path, severity, line, column,
 *     range, message }` shape. Reading the markers back (rather than intercepting the LSP stream)
 *     means we surface precisely what the language server published — including clears.
 *   - A React context exposes the store; `useDiagnostics()` is a `useSyncExternalStore`-backed
 *     hook returning the current diagnostics list. The snapshot reference is cached and only
 *     replaced when the marker set actually changes, so `useSyncExternalStore` stays stable.
 *
 * MonacoEditor calls `diagnosticsStore.attachMonaco(monaco)` once the editor mounts; attaching is
 * idempotent and reference-counted per monaco instance.
 */

import React, {
  createContext,
  useContext,
  useMemo,
  useSyncExternalStore,
  type ReactNode,
} from 'react';
import type { Monaco } from '@monaco-editor/react';

/** Diagnostic severity, normalized away from Monaco's numeric `MarkerSeverity`. */
export type DiagnosticSeverity = 'error' | 'warning' | 'info' | 'hint';

/**
 * A single diagnostic as surfaced to the Problems panel. `line`/`column` are 1-based aliases of
 * the range start (matching Monaco / editor conventions) for convenient display and navigation.
 */
export interface Diagnostic {
  /** Full model URI string, e.g. `file:///workspace/main.tf`. Stable identity for a resource. */
  uri: string;
  /** URI path portion, e.g. `/workspace/main.tf` — convenient for display. */
  path: string;
  severity: DiagnosticSeverity;
  message: string;
  /** Diagnostic source as reported by the language server (e.g. `terraform-ls`), if any. */
  source?: string;
  /** 1-based start line (alias of `startLineNumber`). */
  line: number;
  /** 1-based start column (alias of `startColumn`). */
  column: number;
  startLineNumber: number;
  startColumn: number;
  endLineNumber: number;
  endColumn: number;
}

/** Diagnostic counts grouped by severity. */
export interface DiagnosticCounts {
  error: number;
  warning: number;
  info: number;
  hint: number;
  total: number;
}

// Monaco `MarkerSeverity` enum values (avoids a runtime import of monaco-editor here):
// Hint = 1, Info = 2, Warning = 4, Error = 8.
function mapSeverity(severity: number): DiagnosticSeverity {
  switch (severity) {
    case 8:
      return 'error';
    case 4:
      return 'warning';
    case 2:
      return 'info';
    case 1:
    default:
      return 'hint';
  }
}

const SEVERITY_ORDER: Record<DiagnosticSeverity, number> = {
  error: 0,
  warning: 1,
  info: 2,
  hint: 3,
};

const EMPTY: readonly Diagnostic[] = Object.freeze([]);

type Listener = () => void;

/**
 * External store mirroring Monaco's marker set. Exposes the `subscribe` / `getSnapshot` pair that
 * `useSyncExternalStore` requires, plus `attachMonaco` used by the editor to feed it.
 */
export class DiagnosticsStore {
  private listeners = new Set<Listener>();
  private snapshot: readonly Diagnostic[] = EMPTY;
  private attachments = new Map<Monaco, { dispose: () => void; refCount: number }>();

  /** Subscribe to changes. Returns an unsubscribe function. */
  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  /** Current, referentially-stable diagnostics snapshot. */
  getSnapshot = (): readonly Diagnostic[] => this.snapshot;

  /** Server snapshot (SSR / non-browser): always the frozen empty list. */
  getServerSnapshot = (): readonly Diagnostic[] => EMPTY;

  /**
   * Begin mirroring markers from a monaco instance. Idempotent and reference-counted per instance
   * (multiple editors sharing one monaco register a single marker listener). Returns a detach
   * function that decrements the count and disposes the listener when it reaches zero.
   */
  attachMonaco = (monaco: Monaco): (() => void) => {
    const existing = this.attachments.get(monaco);
    if (existing) {
      existing.refCount += 1;
    } else {
      const sub = monaco.editor.onDidChangeMarkers(() => this.refresh());
      this.attachments.set(monaco, { dispose: () => sub.dispose(), refCount: 1 });
    }
    // Pull the current markers immediately so late subscribers see existing diagnostics.
    this.refresh();

    let detached = false;
    return () => {
      if (detached) return;
      detached = true;
      const entry = this.attachments.get(monaco);
      if (!entry) return;
      entry.refCount -= 1;
      if (entry.refCount <= 0) {
        entry.dispose();
        this.attachments.delete(monaco);
        this.refresh();
      }
    };
  };

  /** Re-read markers across all attached monaco instances and publish a new snapshot if changed. */
  private refresh = (): void => {
    const next: Diagnostic[] = [];
    for (const monaco of this.attachments.keys()) {
      const markers = monaco.editor.getModelMarkers({});
      for (const m of markers) {
        const uri = m.resource.toString();
        next.push({
          uri,
          path: m.resource.path,
          severity: mapSeverity(m.severity as unknown as number),
          message: m.message,
          source: m.source,
          line: m.startLineNumber,
          column: m.startColumn,
          startLineNumber: m.startLineNumber,
          startColumn: m.startColumn,
          endLineNumber: m.endLineNumber,
          endColumn: m.endColumn,
        });
      }
    }

    next.sort(
      (a, b) =>
        a.path.localeCompare(b.path) ||
        a.startLineNumber - b.startLineNumber ||
        a.startColumn - b.startColumn ||
        SEVERITY_ORDER[a.severity] - SEVERITY_ORDER[b.severity],
    );

    // Only publish (and notify) when the diagnostic set actually changed, so the snapshot
    // reference stays stable for useSyncExternalStore.
    if (!diagnosticsEqual(this.snapshot, next)) {
      this.snapshot = next.length === 0 ? EMPTY : next;
      this.emit();
    }
  };

  private emit(): void {
    for (const listener of this.listeners) listener();
  }
}

function diagnosticsEqual(a: readonly Diagnostic[], b: readonly Diagnostic[]): boolean {
  if (a === b) return true;
  if (a.length !== b.length) return false;
  for (let i = 0; i < a.length; i += 1) {
    const x = a[i];
    const y = b[i];
    if (
      x.uri !== y.uri ||
      x.severity !== y.severity ||
      x.message !== y.message ||
      x.source !== y.source ||
      x.startLineNumber !== y.startLineNumber ||
      x.startColumn !== y.startColumn ||
      x.endLineNumber !== y.endLineNumber ||
      x.endColumn !== y.endColumn
    ) {
      return false;
    }
  }
  return true;
}

/** Pure helper: count diagnostics grouped by severity (Requirement 2.4). */
export function countDiagnosticsBySeverity(diagnostics: readonly Diagnostic[]): DiagnosticCounts {
  const counts: DiagnosticCounts = { error: 0, warning: 0, info: 0, hint: 0, total: 0 };
  for (const d of diagnostics) {
    counts[d.severity] += 1;
    counts.total += 1;
  }
  return counts;
}

/**
 * App-wide singleton. The editor pushes markers into it and panels read from it. Using a shared
 * instance keeps the wiring in MonacoEditor to a single additive call and avoids prop drilling.
 */
export const diagnosticsStore = new DiagnosticsStore();

const DiagnosticsContext = createContext<DiagnosticsStore>(diagnosticsStore);

/** Provides a DiagnosticsStore to the tree. Defaults to the shared singleton. */
export function DiagnosticsProvider({
  children,
  store = diagnosticsStore,
}: {
  children: ReactNode;
  store?: DiagnosticsStore;
}): React.ReactElement {
  return <DiagnosticsContext.Provider value={store}>{children}</DiagnosticsContext.Provider>;
}

/** Access the store instance (e.g. to call `attachMonaco` or derive counts imperatively). */
export function useDiagnosticsStore(): DiagnosticsStore {
  return useContext(DiagnosticsContext);
}

/** Subscribe to the current diagnostics list (Requirement 2.2). */
export function useDiagnostics(): readonly Diagnostic[] {
  const store = useContext(DiagnosticsContext);
  return useSyncExternalStore(store.subscribe, store.getSnapshot, store.getServerSnapshot);
}

/** Subscribe to diagnostics and receive per-severity counts (Requirement 2.4). */
export function useDiagnosticCounts(): DiagnosticCounts {
  const diagnostics = useDiagnostics();
  return useMemo(() => countDiagnosticsBySeverity(diagnostics), [diagnostics]);
}
