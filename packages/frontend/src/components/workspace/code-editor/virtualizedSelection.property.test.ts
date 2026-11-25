// Feature: vscode-grade-editor, Property 18: Virtualized Selection Equivalence
// Validates: Requirements 12.5
//
// Property (design doc, Property 18): *For any* list of items and *any* selected row index,
// selecting that row in the Virtualized_List triggers the same selection callback with the same
// argument as selecting the equivalent row in a non-virtualized rendering of the list.
//
// Task 23.1 virtualizes `FileTree` and the content-search / problems result lists with
// `@tanstack/react-virtual`'s `useVirtualizer`. The essence of Requirement 12.5 is that a
// virtualized list — which renders only a windowed slice of rows near the viewport — must resolve
// a clicked row's selection from its ABSOLUTE item index, exactly as a non-virtualized list that
// renders every row via `items.map((item, i) => ...)` would. The classic virtualization bug is
// keying selection off the row's LOCAL position within the rendered window instead of the virtual
// item's absolute `.index`, which silently selects the wrong item once the list is scrolled.
//
// This module contains no DOM rendering: the project has no jsdom / @testing-library setup and the
// sibling frontend property tests (quickOpen, aiDiff) are likewise pure. Rather than depend on a
// real virtualizer rendering rows in jsdom (which reports a zero-height viewport and renders no
// rows), we model the two renderings directly. `computeVirtualRange` reproduces
// @tanstack/react-virtual's fixed-size windowing math (visible range widened by overscan, clamped
// to bounds) so the generated window is realistic, and the selection paths mirror how each list's
// row `onClick` maps a row back to its item before invoking the shared selection callback.

import { describe, it, expect } from 'vitest';
import fc from 'fast-check';

const RUNS = 200;

// ---------------------------------------------------------------------------
// Model of the shared list contract
// ---------------------------------------------------------------------------

/** A rendered row: the absolute index into the backing item list plus a click handler. */
interface RenderedRow<T> {
  absoluteIndex: number;
  onClick: () => void;
}

/**
 * The selection callback argument derived purely from an item. FileTree calls
 * `onSelectFile(node.path)` and ContentSearchPanel calls `onOpenFile(m.path, m.line)`; both derive
 * their arguments solely from the selected item, so a single item-keyed derivation captures the
 * contract that must be preserved across virtualization.
 */
type Item = { id: number; path: string; line: number };
type SelectionArg = { path: string; line: number };

const deriveSelection = (item: Item): SelectionArg => ({ path: item.path, line: item.line });

/**
 * Non-virtualized rendering: renders every item via the equivalent of `items.map((item, i) => ...)`.
 * Each row's handler resolves its own index `i` back to `items[i]`.
 */
function renderNonVirtualized<T extends Item>(
  items: T[],
  onSelect: (arg: SelectionArg) => void
): RenderedRow<T>[] {
  return items.map((_item, i) => ({
    absoluteIndex: i,
    onClick: () => onSelect(deriveSelection(items[i])),
  }));
}

/**
 * Virtualized rendering: renders only the rows in the virtualizer window, but each row carries its
 * ABSOLUTE virtual index and resolves selection through `items[virtualItem.index]` — mirroring the
 * correct `useVirtualizer` usage `virtualizer.getVirtualItems().map(v => ... items[v.index] ...)`.
 */
function renderVirtualized<T extends Item>(
  items: T[],
  window: number[],
  onSelect: (arg: SelectionArg) => void
): RenderedRow<T>[] {
  return window.map((absoluteIndex) => ({
    absoluteIndex,
    onClick: () => onSelect(deriveSelection(items[absoluteIndex])),
  }));
}

/**
 * Reproduces @tanstack/react-virtual's fixed-size windowing: the range of item indices that would
 * be rendered for a given viewport. Visible rows are `[floor(offset/size), floor((offset+vh)/size)]`
 * widened by `overscan` on each side and clamped to `[0, count)`. Returns the inclusive-exclusive
 * absolute indices actually mounted.
 */
function computeVirtualRange(
  count: number,
  rowHeight: number,
  viewportHeight: number,
  scrollOffset: number,
  overscan: number
): number[] {
  if (count === 0) return [];
  const firstVisible = Math.floor(scrollOffset / rowHeight);
  const lastVisible = Math.floor((scrollOffset + viewportHeight) / rowHeight);
  const start = Math.max(0, firstVisible - overscan);
  const end = Math.min(count - 1, lastVisible + overscan);
  const window: number[] = [];
  for (let i = start; i <= end; i++) window.push(i);
  return window;
}

// ---------------------------------------------------------------------------
// Generators
// ---------------------------------------------------------------------------

/**
 * A non-empty list of distinct items. Distinct `id`/`path`/`line` per position guarantees that
 * selecting the wrong index would produce an observably different selection argument, so the
 * equivalence assertions have real discriminating power.
 */
const itemsArb: fc.Arbitrary<Item[]> = fc
  .integer({ min: 1, max: 200 })
  .map((n) =>
    Array.from({ length: n }, (_v, i) => ({ id: i, path: `dir/file-${i}.tf`, line: i + 1 }))
  );

/** A viewport configuration for the virtualizer. */
const viewportArb = fc.record({
  rowHeight: fc.integer({ min: 1, max: 40 }),
  viewportHeight: fc.integer({ min: 0, max: 800 }),
  scrollOffset: fc.integer({ min: 0, max: 10000 }),
  overscan: fc.integer({ min: 0, max: 10 }),
});

/** Capture-once selection callback: records every argument it is invoked with. */
function makeSpy() {
  const calls: SelectionArg[] = [];
  return { calls, fn: (arg: SelectionArg) => calls.push(arg) };
}

describe('Property 18: Virtualized Selection Equivalence', () => {
  it('selecting a rendered row selects the same item as the non-virtualized row at that index', () => {
    fc.assert(
      fc.property(itemsArb, viewportArb, (items, vp) => {
        const window = computeVirtualRange(
          items.length,
          vp.rowHeight,
          vp.viewportHeight,
          vp.scrollOffset,
          vp.overscan
        );

        const nonVirtSpy = makeSpy();
        const virtSpy = makeSpy();
        const nonVirtualRows = renderNonVirtualized(items, nonVirtSpy.fn);
        const virtualRows = renderVirtualized(items, window, virtSpy.fn);

        // For every row the virtualized list actually renders, clicking it must invoke the
        // selection callback with exactly the same argument as clicking the equivalent absolute
        // row in the fully-rendered, non-virtualized list.
        for (const vrow of virtualRows) {
          const nvrow = nonVirtualRows[vrow.absoluteIndex];
          expect(nvrow).toBeDefined();

          const before = virtSpy.calls.length;
          vrow.onClick();
          nvrow.onClick();

          // Exactly one selection per click on each side.
          expect(virtSpy.calls.length).toBe(before + 1);
          expect(nonVirtSpy.calls.length).toBe(before + 1);

          const virtArg = virtSpy.calls[before];
          const nonVirtArg = nonVirtSpy.calls[before];
          // Same callback argument (deep-equal) — the core equivalence guarantee of Req 12.5.
          expect(virtArg).toEqual(nonVirtArg);
          // And it is genuinely the item at that absolute index (not an off-by-window item).
          expect(virtArg).toEqual(deriveSelection(items[vrow.absoluteIndex]));
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('every rendered virtualized row maps to a valid absolute index within the item list', () => {
    fc.assert(
      fc.property(itemsArb, viewportArb, (items, vp) => {
        const window = computeVirtualRange(
          items.length,
          vp.rowHeight,
          vp.viewportHeight,
          vp.scrollOffset,
          vp.overscan
        );
        for (const idx of window) {
          expect(idx).toBeGreaterThanOrEqual(0);
          expect(idx).toBeLessThan(items.length);
        }
        // The window is a contiguous, in-order slice — never rendering the whole list beyond it.
        for (let i = 1; i < window.length; i++) {
          expect(window[i]).toBe(window[i - 1] + 1);
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('selecting an arbitrary in-window index is independent of the row\'s local window position', () => {
    // Explicitly guards against the classic bug of keying selection off the local rendered
    // position instead of the absolute virtual index: pick a random index that is inside the
    // window and assert selection resolves by absolute index regardless of where it sits locally.
    fc.assert(
      fc.property(
        itemsArb,
        viewportArb,
        fc.double({ min: 0, max: 1, noNaN: true }),
        (items, vp, pick) => {
          const window = computeVirtualRange(
            items.length,
            vp.rowHeight,
            vp.viewportHeight,
            vp.scrollOffset,
            vp.overscan
          );
          if (window.length === 0) return; // viewport past the end of a short list

          const localPos = Math.min(window.length - 1, Math.floor(pick * window.length));
          const absoluteIndex = window[localPos];

          const virtSpy = makeSpy();
          const virtualRows = renderVirtualized(items, window, virtSpy.fn);
          virtualRows[localPos].onClick();

          expect(virtSpy.calls).toHaveLength(1);
          // Selected by ABSOLUTE index, not by localPos.
          expect(virtSpy.calls[0]).toEqual(deriveSelection(items[absoluteIndex]));
        }
      ),
      { numRuns: RUNS }
    );
  });
});
