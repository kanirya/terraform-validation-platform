/**
 * Pure fuzzy-ranking helpers for the Ctrl+P Quick Open overlay (task 20.1). The overlay in
 * `IDE.tsx` used to filter the flattened workspace file list with a substring `.includes()`
 * check; it now ranks candidates with the `fzf` library, which exposes an explicit numeric
 * score and a stable tiebreak.
 *
 * The ranking logic is factored out here as pure functions — free of React, Monaco, and any
 * I/O — so it can be unit- and property-tested in isolation (task 20.3 / Property 11).
 *
 * Behavior (Requirements 7.1, 7.2, 7.3, 7.5):
 *   - A non-empty query returns exactly the fuzzy-matching subset ordered by non-increasing
 *     match score, so the first result carries the maximum score ("the highest-ranked" item is
 *     well-defined and is what Enter opens).
 *   - An empty query returns the candidate list unranked (score 0), which the overlay renders as
 *     its default list of workspace files.
 */

import { Fzf } from 'fzf';

/** A single ranked candidate: the original item plus its fuzzy score and matched positions. */
export interface RankedMatch<T> {
  /** The original candidate item, untouched. */
  item: T;
  /** The `fzf` match score. Higher means a better match. `0` for the empty-query default list. */
  score: number;
  /** Indices within the selected string that matched the query (empty for the default list). */
  positions: Set<number>;
}

/**
 * Fuzzy-rank `items` against `query` using `fzf`, keying each item on the string returned by
 * `selector`.
 *
 * For a non-empty query the result is exactly the matching subset, ordered by non-increasing
 * score (Requirements 7.1, 7.2); `fzf` sorts descending by default, so `result[0]` holds the
 * maximum score. For an empty/whitespace-only query every item is returned in input order with a
 * score of `0` (Requirement 7.5). The input array is never mutated.
 */
export function rankFuzzy<T>(
  items: readonly T[],
  query: string,
  selector: (item: T) => string
): RankedMatch<T>[] {
  const trimmed = query.trim();
  if (trimmed === '') {
    return items.map((item) => ({ item, score: 0, positions: new Set<number>() }));
  }
  // Wrap each item with its precomputed key. Using a concrete object element type (rather than a
  // bare generic `T`) lets `fzf`'s conditional options type resolve to its selector-required
  // branch, so the `selector` below type-checks.
  const entries = items.map((item) => ({ item, key: selector(item) }));
  const fzf = new Fzf(entries, { selector: (e) => e.key });
  return fzf
    .find(trimmed)
    .map((r) => ({ item: r.item.item, score: r.score, positions: r.positions }));
}
