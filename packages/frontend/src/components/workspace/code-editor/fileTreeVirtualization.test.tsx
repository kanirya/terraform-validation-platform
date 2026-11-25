// @vitest-environment jsdom
//
// Feature: vscode-grade-editor
// Validates: Requirements 12.1, 12.2, 12.3, 12.4
//
// Example tests for file-tree virtualization rendering and scrolling (task 23.3):
//   - 12.1 / 12.3  A Virtualized_List renders only the rows within or near the visible viewport.
//   - 12.2 / 12.4  Scrolling renders the rows that enter the visible viewport.
//
// FileTree (task 23.1) virtualizes a nested tree by first flattening the currently-visible nodes
// into a linear row list via the pure `flattenVisibleNodes`, then windowing that list with
// `@tanstack/react-virtual`'s `useVirtualizer`. This file exercises both halves of that design:
//
//   1. The data-level essence of "only near-viewport / visible rows render" (DOM-free, deterministic):
//      collapsed subtrees are NOT flattened into rows, and expanding a directory adds its children
//      as rows. Only rows that are eligible to be flattened can ever be rendered, so proving the
//      flat list tracks visibility is the foundation of Requirements 12.1/12.3 and 12.2/12.4.
//
//   2. A jsdom render of FileTree with a mocked `useVirtualizer` that returns a fixed window. jsdom
//      reports a zero-height viewport, so a real virtualizer renders 0 rows; mocking the window lets
//      us assert that ONLY the windowed rows are mounted in the DOM (12.1/12.3) and that changing
//      the window — a simulated scroll — swaps which rows are mounted (12.2/12.4).

import React from 'react';
import { describe, it, expect, vi, afterEach } from 'vitest';
import { render, screen, cleanup } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

// ── Mock @tanstack/react-virtual so we control the rendered window in jsdom ──────────────────────
// The real virtualizer measures the scroll element; jsdom reports height 0 and it renders nothing.
// This mock returns whatever absolute indices `mockWindow` currently holds, shaped exactly like the
// real `getVirtualItems()` output (`{ index, key, start }`), so FileTree's row-resolution code path
// is exercised unchanged. Mutating `mockWindow` and re-rendering simulates a scroll.
let mockWindow: number[] = [];
vi.mock('@tanstack/react-virtual', () => ({
  useVirtualizer: (opts: { count: number; estimateSize: () => number }) => {
    const size = opts.estimateSize();
    return {
      getTotalSize: () => opts.count * size,
      getVirtualItems: () =>
        mockWindow
          .filter((index) => index >= 0 && index < opts.count)
          .map((index) => ({ index, key: index, start: index * size })),
    };
  },
}));

import FileTree, { flattenVisibleNodes } from './FileTree';

afterEach(() => {
  cleanup();
  mockWindow = [];
});

// ── Fixtures ─────────────────────────────────────────────────────────────────────────────────────

interface FileNode {
  name: string;
  path: string;
  type: 'file' | 'directory';
  children?: FileNode[];
}

/** A small nested tree used for the pure flattening tests. */
function nestedTree(): FileNode[] {
  return [
    {
      name: 'alpha',
      path: 'alpha',
      type: 'directory',
      children: [
        { name: 'a1.tf', path: 'alpha/a1.tf', type: 'file' },
        { name: 'a2.tf', path: 'alpha/a2.tf', type: 'file' },
      ],
    },
    {
      name: 'beta',
      path: 'beta',
      type: 'directory',
      children: [
        {
          name: 'b1',
          path: 'beta/b1',
          type: 'directory',
          children: [{ name: 'deep.tf', path: 'beta/b1/deep.tf', type: 'file' }],
        },
        { name: 'b2.tf', path: 'beta/b2.tf', type: 'file' },
      ],
    },
    { name: 'zeta.tf', path: 'zeta.tf', type: 'file' },
  ];
}

/** A long flat list of zero-padded files whose alphabetical order equals their numeric index. */
function flatFiles(count: number): FileNode[] {
  return Array.from({ length: count }, (_v, i) => {
    const name = `file-${String(i).padStart(3, '0')}.tf`;
    return { name, path: name, type: 'file' as const };
  });
}

const nodePaths = (rows: ReturnType<typeof flattenVisibleNodes>): string[] =>
  rows.filter((r): r is Extract<typeof r, { kind: 'node' }> => r.kind === 'node').map((r) => r.node.path);

// Inert no-op props for the callbacks FileTree requires but these tests do not drive.
const noopProps = {
  onCreateFile: () => {},
  onCreateFolder: () => {},
  onDeleteFile: () => {},
  onRenameFile: () => {},
  modifiedFiles: new Set<string>(),
};

// ── 1. Pure flattening: only currently-visible (expanded) nodes become rows ──────────────────────

describe('flattenVisibleNodes — only visible rows are flattened (Req 12.1, 12.3)', () => {
  it('does NOT flatten children of a collapsed directory', () => {
    // With nothing expanded, only the top-level nodes are eligible to render — the essence of
    // "render only rows within/near the viewport": collapsed subtrees never enter the row list.
    const rows = flattenVisibleNodes(nestedTree(), new Set(), null);

    expect(nodePaths(rows)).toEqual(['alpha', 'beta', 'zeta.tf']);
    // No descendant of any collapsed directory leaked into the rows.
    expect(nodePaths(rows)).not.toContain('alpha/a1.tf');
    expect(nodePaths(rows)).not.toContain('beta/b1');
    expect(nodePaths(rows)).not.toContain('beta/b1/deep.tf');
  });

  it('flattens all top-level rows at depth 0 regardless of subtree size', () => {
    const rows = flattenVisibleNodes(nestedTree(), new Set(), null);
    for (const r of rows) {
      if (r.kind === 'node') expect(r.depth).toBe(0);
    }
    expect(rows).toHaveLength(3);
  });
});

describe('flattenVisibleNodes — expanding reveals newly-visible rows (Req 12.2, 12.4)', () => {
  it('adds a directory\'s children as rows when it is expanded', () => {
    const collapsed = flattenVisibleNodes(nestedTree(), new Set(), null);
    const expanded = flattenVisibleNodes(nestedTree(), new Set(['alpha']), null);

    // Expanding "alpha" surfaces exactly its two children, at the next indentation depth.
    expect(nodePaths(expanded)).toEqual(['alpha', 'alpha/a1.tf', 'alpha/a2.tf', 'beta', 'zeta.tf']);
    expect(expanded.length).toBe(collapsed.length + 2);
    const a1 = expanded.find((r) => r.kind === 'node' && r.node.path === 'alpha/a1.tf');
    expect(a1 && a1.kind === 'node' && a1.depth).toBe(1);
  });

  it('reveals nested children only along expanded paths, not siblings', () => {
    // Expand beta and beta/b1: deep.tf becomes visible, but alpha stays collapsed.
    const rows = flattenVisibleNodes(nestedTree(), new Set(['beta', 'beta/b1']), null);

    expect(nodePaths(rows)).toEqual([
      'alpha', // still collapsed → no alpha children
      'beta',
      'beta/b1',
      'beta/b1/deep.tf', // revealed by expanding beta AND beta/b1
      'beta/b2.tf',
      'zeta.tf',
    ]);
    expect(nodePaths(rows)).not.toContain('alpha/a1.tf');

    const deep = rows.find((r) => r.kind === 'node' && r.node.path === 'beta/b1/deep.tf');
    expect(deep && deep.kind === 'node' && deep.depth).toBe(2);
  });

  it('does not reveal grandchildren when only the parent (not the child dir) is expanded', () => {
    // beta expanded but beta/b1 collapsed → b1 shows, deep.tf does not.
    const rows = flattenVisibleNodes(nestedTree(), new Set(['beta']), null);
    expect(nodePaths(rows)).toContain('beta/b1');
    expect(nodePaths(rows)).not.toContain('beta/b1/deep.tf');
  });
});

// ── 2. jsdom render with a mocked virtualizer window ─────────────────────────────────────────────

describe('FileTree render — only windowed rows mount, scrolling swaps them (Req 12.1–12.4)', () => {
  it('renders only the rows in the virtualizer window, not the whole list', () => {
    // A 100-file tree, but the virtualizer window exposes only rows 0..2 (viewport + overscan).
    mockWindow = [0, 1, 2];
    render(<FileTree nodes={flatFiles(100)} activeFile={null} onSelectFile={() => {}} {...noopProps} />);

    // The three windowed rows are in the DOM (Req 12.1/12.3).
    expect(screen.getByText('file-000.tf')).toBeInTheDocument();
    expect(screen.getByText('file-001.tf')).toBeInTheDocument();
    expect(screen.getByText('file-002.tf')).toBeInTheDocument();

    // Rows far outside the window are NOT mounted — the point of virtualization.
    expect(screen.queryByText('file-050.tf')).not.toBeInTheDocument();
    expect(screen.queryByText('file-099.tf')).not.toBeInTheDocument();

    // Exactly the windowed rows are mounted (nothing extra).
    expect(screen.getAllByText(/^file-\d{3}\.tf$/)).toHaveLength(3);
  });

  it('renders newly-visible rows after a simulated scroll (window change)', () => {
    mockWindow = [0, 1, 2];
    const { rerender } = render(
      <FileTree nodes={flatFiles(100)} activeFile={null} onSelectFile={() => {}} {...noopProps} />
    );
    expect(screen.getByText('file-000.tf')).toBeInTheDocument();

    // Simulate scrolling down: the virtualizer now exposes a later window.
    mockWindow = [40, 41, 42, 43];
    rerender(
      <FileTree nodes={flatFiles(100)} activeFile={null} onSelectFile={() => {}} {...noopProps} />
    );

    // Rows scrolled out of view are unmounted (Req 12.4).
    expect(screen.queryByText('file-000.tf')).not.toBeInTheDocument();
    // Rows that entered the viewport are now rendered (Req 12.2/12.4).
    expect(screen.getByText('file-040.tf')).toBeInTheDocument();
    expect(screen.getByText('file-043.tf')).toBeInTheDocument();
    expect(screen.getAllByText(/^file-\d{3}\.tf$/)).toHaveLength(4);
  });

  it('a newly-visible row selects its own file when clicked', () => {
    // Guards that a scrolled-in row is fully interactive and resolves to the correct file, not an
    // off-by-window neighbor — the rendering counterpart of the selection-equivalence property.
    const onSelectFile = vi.fn();
    mockWindow = [10, 11, 12];
    render(<FileTree nodes={flatFiles(100)} activeFile={null} onSelectFile={onSelectFile} {...noopProps} />);

    screen.getByText('file-011.tf').click();

    expect(onSelectFile).toHaveBeenCalledTimes(1);
    expect(onSelectFile).toHaveBeenCalledWith('file-011.tf');
  });
});
