import React, { useMemo, useRef } from 'react';
import { useVirtualizer } from '@tanstack/react-virtual';
import {
  useDiagnostics,
  countDiagnosticsBySeverity,
  type Diagnostic,
  type DiagnosticSeverity,
  type DiagnosticCounts,
} from './DiagnosticsStore';
import styles from './ProblemsPanel.module.css';

// ---------------------------------------------------------------------------
// ProblemsPanel
//
// The dedicated Problems panel that lists every LSP Diagnostic surfaced by the
// DiagnosticsStore (task 15.2), which mirrors the markers terraform-ls publishes
// into Monaco. It renders each diagnostic with its severity, file path, line
// number, and message (Requirement 2.1), reflects the current diagnostic set as
// terraform-ls republishes (Requirement 2.2 — handled by the store subscription),
// shows per-severity counts (Requirement 2.4), invokes `onOpenFile` on select to
// navigate the editor to the referenced location (Requirement 2.3), and renders a
// no-problems state when empty (Requirement 2.6).
//
// terraform validate integration (Requirement 2.5):
//   The platform does not currently expose a workspace-scoped `terraform validate`
//   endpoint that returns diagnostics in this shape (the existing validate surfaces
//   are the designer `validateDesign` and the desktop-only `validateLocally`). Rather
//   than couple this panel to a not-yet-available API, the component accepts an
//   optional `extraDiagnostics` prop and merges it with the LSP diagnostics as a
//   union. Wiring real `terraform validate` results into `extraDiagnostics` is
//   deferred to whoever exposes that API; the merge/count logic here already treats
//   both sources uniformly, so no further change to this component will be required.
// ---------------------------------------------------------------------------

export interface ProblemsPanelProps {
  /** Open the referenced file and move the editor cursor to (line, column) — Requirement 2.3. */
  onOpenFile: (path: string, line: number, column: number) => void;
  /**
   * Additional diagnostics to display alongside the LSP diagnostics — e.g. `terraform validate`
   * results once the platform exposes them (Requirement 2.5). Merged as a union with the
   * DiagnosticsStore diagnostics.
   */
  extraDiagnostics?: readonly Diagnostic[];
}

/** Stable display order: errors first, then warnings, info, hints. */
const SEVERITY_ORDER: Record<DiagnosticSeverity, number> = {
  error: 0,
  warning: 1,
  info: 2,
  hint: 3,
};

/** Glyph shown per severity, mirroring VS Code's Problems panel iconography. */
const SEVERITY_GLYPH: Record<DiagnosticSeverity, string> = {
  error: '✖',
  warning: '⚠',
  info: 'ⓘ',
  hint: '💡',
};

/**
 * Pure helper: merge LSP diagnostics with any extra (e.g. `terraform validate`) diagnostics into a
 * single, stably-ordered list (Requirement 2.5). The result is the multiset union of both inputs
 * — every diagnostic from either source is preserved — ordered by file path, then start line, then
 * start column, then severity. Extracted so the merge/sort can be unit-tested without a DOM.
 */
export function mergeDiagnostics(
  lspDiagnostics: readonly Diagnostic[],
  extraDiagnostics: readonly Diagnostic[] = []
): Diagnostic[] {
  const merged = [...lspDiagnostics, ...extraDiagnostics];
  merged.sort(
    (a, b) =>
      a.path.localeCompare(b.path) ||
      a.startLineNumber - b.startLineNumber ||
      a.startColumn - b.startColumn ||
      SEVERITY_ORDER[a.severity] - SEVERITY_ORDER[b.severity]
  );
  return merged;
}

/** Format the per-severity summary shown in the panel header (Requirement 2.4). */
export function formatSeveritySummary(counts: DiagnosticCounts): string {
  return `${counts.error} Errors, ${counts.warning} Warnings, ${counts.info} Info, ${counts.hint} Hints`;
}

/** A stable-enough key for a diagnostic row (identity is (uri, position, severity, message)). */
function diagnosticKey(d: Diagnostic, index: number): string {
  return `${d.uri}:${d.startLineNumber}:${d.startColumn}:${d.severity}:${index}`;
}

const ProblemsPanel: React.FC<ProblemsPanelProps> = ({ onOpenFile, extraDiagnostics }) => {
  const lspDiagnostics = useDiagnostics();

  const diagnostics = useMemo(
    () => mergeDiagnostics(lspDiagnostics, extraDiagnostics),
    [lspDiagnostics, extraDiagnostics]
  );

  const counts = useMemo(() => countDiagnosticsBySeverity(diagnostics), [diagnostics]);

  // Virtualize the diagnostics list so only rows near the viewport render (Requirements 12.3, 12.4).
  // `.list` is the scroll container (flex:1 + overflow-y:auto inside the fixed-height panel).
  const listRef = useRef<HTMLDivElement>(null);
  const rowVirtualizer = useVirtualizer({
    count: diagnostics.length,
    getScrollElement: () => listRef.current,
    estimateSize: () => 24,
    overscan: 12,
  });

  return (
    <div className={styles.panel} aria-label="Problems">
      <div className={styles.header}>
        <span className={styles.headerTitle}>Problems</span>
        <span className={styles.counts} aria-label={formatSeveritySummary(counts)}>
          <span className={styles.count} title={`${counts.error} errors`}>
            <span className={`${styles.glyph} ${styles.error}`}>{SEVERITY_GLYPH.error}</span>
            {counts.error}
          </span>
          <span className={styles.count} title={`${counts.warning} warnings`}>
            <span className={`${styles.glyph} ${styles.warning}`}>{SEVERITY_GLYPH.warning}</span>
            {counts.warning}
          </span>
          <span className={styles.count} title={`${counts.info} info`}>
            <span className={`${styles.glyph} ${styles.info}`}>{SEVERITY_GLYPH.info}</span>
            {counts.info}
          </span>
          <span className={styles.count} title={`${counts.hint} hints`}>
            <span className={`${styles.glyph} ${styles.hint}`}>{SEVERITY_GLYPH.hint}</span>
            {counts.hint}
          </span>
        </span>
      </div>

      {diagnostics.length === 0 ? (
        <div className={styles.noProblems}>No problems have been detected in the workspace.</div>
      ) : (
        // `.list` is the scroll container; the inner spacer is sized to the full virtual height so
        // only the rows near the viewport are mounted and absolutely positioned by their offset.
        <div className={styles.list} ref={listRef}>
          <div
            role="list"
            style={{ height: `${rowVirtualizer.getTotalSize()}px`, position: 'relative', width: '100%' }}
          >
            {rowVirtualizer.getVirtualItems().map((virtualRow) => {
              // Resolve the diagnostic from its ABSOLUTE index into the list (never a local window
              // position) so selection is identical to a non-virtualized render (Requirement 12.5).
              const d = diagnostics[virtualRow.index];
              if (!d) return null;
              return (
                <div
                  key={diagnosticKey(d, virtualRow.index)}
                  className={styles.item}
                  role="listitem"
                  tabIndex={0}
                  title={`${d.path}:${d.line}:${d.column}`}
                  style={{
                    position: 'absolute',
                    top: 0,
                    left: 0,
                    width: '100%',
                    height: `${virtualRow.size}px`,
                    transform: `translateY(${virtualRow.start}px)`,
                  }}
                  onClick={() => onOpenFile(d.path, d.line, d.column)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault();
                      onOpenFile(d.path, d.line, d.column);
                    }
                  }}
                >
                  <span
                    className={`${styles.glyph} ${styles[d.severity]}`}
                    aria-label={d.severity}
                    title={d.severity}
                  >
                    {SEVERITY_GLYPH[d.severity]}
                  </span>
                  <span className={styles.message}>{d.message}</span>
                  {d.source && <span className={styles.source}>{d.source}</span>}
                  <span className={styles.location}>
                    <span className={styles.path}>{d.path}</span>
                    <span className={styles.position}>
                      :{d.line}:{d.column}
                    </span>
                  </span>
                </div>
              );
            })}
          </div>
        </div>
      )}
    </div>
  );
};

export default ProblemsPanel;
