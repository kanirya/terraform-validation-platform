import React, { useEffect, useRef, useState } from 'react';
import { useVirtualizer } from '@tanstack/react-virtual';
import { searchCode, type SearchMatch } from '../../../api/editor';
import styles from './ContentSearchPanel.module.css';

/** Estimated fixed row height (px) for a result row (path/line line + preview line + padding). */
const RESULT_ROW_HEIGHT = 44;

/** Stable empty result list so the virtualizer's `count` is 0 outside the results state. */
const NO_MATCHES: SearchMatch[] = [];

// ---------------------------------------------------------------------------
// ContentSearchPanel
//
// Full-text content search across a workspace, backed by the ripgrep-based
// Content_Search endpoint (GET /api/v1/workspaces/{id}/code/search) via the
// `searchCode` API client. This replaces the filename-only `.includes()` panel
// that the IDE ships today.
//
// Behavior (Requirements 6.2, 6.3, 6.4, 6.5, 6.6):
//   - Debounces the query input and requests content matches (6.2, 6.5).
//   - Renders each match with file path, line number, and a preview (6.3).
//   - Invokes `onOpenFile(path, line)` when a result is selected (6.4).
//   - Shows a no-results state when a non-empty query matches nothing (6.6).
//   - Degrades gracefully when the search backend is unavailable: a 503
//     "search-unavailable" response renders a distinct "search unavailable"
//     state rather than an error.
//
// This component is self-contained; wiring it into IDE.tsx is handled by a
// separate task.
// ---------------------------------------------------------------------------

export interface ContentSearchPanelProps {
  workspaceId: string;
  onOpenFile: (path: string, line: number) => void;
  /** Maximum number of matches to request (optional; server applies its own cap). */
  maxResults?: number;
  /** Debounce delay in milliseconds before a query is issued. */
  debounceMs?: number;
}

/** Discriminated state of the search panel, derived from the last query outcome. */
export type SearchState =
  | { status: 'idle' }
  | { status: 'loading' }
  | { status: 'results'; matches: SearchMatch[] }
  | { status: 'empty' }
  | { status: 'unavailable' }
  | { status: 'error'; message: string };

/**
 * Classifies whether an error from the search client represents the backend's
 * 503 "search-unavailable" response (ripgrep binary missing / disabled), as
 * opposed to a genuine failure. `fetchApi` surfaces non-2xx responses as
 * `Error("API <status>: <body>")`, so we match on the status and the documented
 * "search-unavailable" marker.
 */
export function isSearchUnavailableError(err: unknown): boolean {
  const message = err instanceof Error ? err.message : String(err ?? '');
  return message.includes('API 503') || message.toLowerCase().includes('search-unavailable');
}

/**
 * Pure search routine: runs a query through the injected search function and
 * maps the outcome to a {@link SearchState}. Extracted from the component so the
 * state transitions can be unit-tested without a DOM.
 */
export async function performContentSearch(
  search: (query: string, max?: number) => Promise<SearchMatch[]>,
  query: string,
  maxResults?: number
): Promise<SearchState> {
  const trimmed = query.trim();
  if (!trimmed) return { status: 'idle' };
  try {
    const matches = await search(trimmed, maxResults);
    if (!matches || matches.length === 0) return { status: 'empty' };
    return { status: 'results', matches };
  } catch (err) {
    if (isSearchUnavailableError(err)) return { status: 'unavailable' };
    return { status: 'error', message: err instanceof Error ? err.message : String(err) };
  }
}

const ContentSearchPanel: React.FC<ContentSearchPanelProps> = ({
  workspaceId,
  onOpenFile,
  maxResults,
  debounceMs = 250,
}) => {
  const [query, setQuery] = useState('');
  const [state, setState] = useState<SearchState>({ status: 'idle' });

  // Monotonically increasing request id so out-of-order responses from stale
  // (superseded) queries are discarded.
  const requestSeq = useRef(0);

  // Virtualize the results list so only rows near the viewport render (Requirements 12.3, 12.4).
  // `.results` is the scroll container; hooks must run unconditionally, so `count` is 0 whenever the
  // panel is not showing results.
  const matches = state.status === 'results' ? state.matches : NO_MATCHES;
  const resultsRef = useRef<HTMLDivElement>(null);
  const rowVirtualizer = useVirtualizer({
    count: matches.length,
    getScrollElement: () => resultsRef.current,
    estimateSize: () => RESULT_ROW_HEIGHT,
    overscan: 12,
  });

  useEffect(() => {
    const trimmed = query.trim();
    if (!trimmed) {
      requestSeq.current += 1; // invalidate any in-flight request
      setState({ status: 'idle' });
      return;
    }

    const seq = ++requestSeq.current;
    setState({ status: 'loading' });

    const timer = window.setTimeout(async () => {
      const next = await performContentSearch(
        (q, max) => searchCode(workspaceId, q, max),
        trimmed,
        maxResults
      );
      // Ignore results from a query that has since been superseded.
      if (seq === requestSeq.current) setState(next);
    }, debounceMs);

    return () => window.clearTimeout(timer);
  }, [query, workspaceId, maxResults, debounceMs]);

  return (
    <div className={styles.panel}>
      <input
        className={styles.input}
        type="text"
        placeholder="Search in files..."
        value={query}
        aria-label="Search file contents"
        onChange={(e) => setQuery(e.target.value)}
      />

      {state.status === 'idle' && (
        <div className={styles.stateMessage}>Type to search across workspace files.</div>
      )}

      {state.status === 'loading' && <div className={styles.stateMessage}>Searching…</div>}

      {state.status === 'empty' && (
        <div className={styles.stateMessage}>No results found.</div>
      )}

      {state.status === 'unavailable' && (
        <div className={styles.stateUnavailable}>
          Search is unavailable. Content search requires the search backend, which is not
          currently available.
        </div>
      )}

      {state.status === 'error' && (
        <div className={styles.stateError}>Search failed: {state.message}</div>
      )}

      {state.status === 'results' && (
        // `.results` is the scroll container; the inner spacer is sized to the full virtual height
        // so only rows near the viewport are mounted and absolutely positioned by their offset.
        <div className={styles.results} ref={resultsRef}>
          <div style={{ height: `${rowVirtualizer.getTotalSize()}px`, position: 'relative', width: '100%' }}>
            {rowVirtualizer.getVirtualItems().map((virtualRow) => {
              // Resolve the match from its ABSOLUTE index into `matches` (never a local window
              // position) so selection is identical to a non-virtualized render (Requirement 12.5).
              const m = matches[virtualRow.index];
              if (!m) return null;
              return (
                <div
                  key={`${m.path}:${m.line}:${m.column}:${virtualRow.index}`}
                  className={styles.resultItem}
                  role="button"
                  tabIndex={0}
                  title={`${m.path}:${m.line}`}
                  style={{
                    position: 'absolute',
                    top: 0,
                    left: 0,
                    width: '100%',
                    height: `${virtualRow.size}px`,
                    transform: `translateY(${virtualRow.start}px)`,
                  }}
                  onClick={() => onOpenFile(m.path, m.line)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault();
                      onOpenFile(m.path, m.line);
                    }
                  }}
                >
                  <div className={styles.resultLocation}>
                    <span className={styles.resultPath}>{m.path}</span>
                    <span className={styles.resultLine}>:{m.line}</span>
                  </div>
                  <div className={styles.resultPreview}>{m.preview}</div>
                </div>
              );
            })}
          </div>
        </div>
      )}
    </div>
  );
};

export default ContentSearchPanel;
