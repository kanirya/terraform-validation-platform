/**
 * Feature: vscode-grade-editor, Property 11: Fuzzy Ranking Monotonicity
 * Validates: Requirements 7.1, 7.2, 7.3, 8.3
 *
 * Property-based tests for the pure fuzzy-ranking core shared by the Ctrl+P Quick Open overlay
 * (`rankFuzzy`) and the Ctrl+Shift+P Command Palette (`rankCommands`, which delegates to it).
 *
 * Across randomly generated candidate lists and queries we assert three invariants:
 *   1. Results are ordered by non-increasing score, so `results[0]` carries the maximum score
 *      (Requirements 7.1, 7.2 — "the highest-ranked" item is well-defined; 8.3 — commands share
 *      the identical ordering semantics).
 *   2. Every returned item is a member of the input candidate list (subset), and for a non-empty
 *      query every returned item actually fuzzy-matches the query (fzf only returns matches —
 *      Requirement 7.3).
 *   3. An empty/whitespace query returns all candidates in input order with score 0.
 */

import { describe, it, expect } from 'vitest';
import fc from 'fast-check';
import { rankFuzzy } from './quickOpen';
import { rankCommands, type Command } from './commandPaletteCore';

const RUNS = 200;

/** Identity selector for ranking a list of plain strings. */
const identity = (s: string) => s;

/**
 * A subsequence (fuzzy) match check mirroring fzf's fundamental matching contract: every
 * character of `query` appears in `text` in order (case-insensitive). fzf never returns a
 * candidate that is not a subsequence match, so this must hold for every returned item.
 */
function isSubsequence(query: string, text: string): boolean {
  const q = query.toLowerCase();
  const t = text.toLowerCase();
  let qi = 0;
  for (let ti = 0; ti < t.length && qi < q.length; ti++) {
    if (t[ti] === q[qi]) qi++;
  }
  return qi === q.length;
}

// Candidate strings: non-empty, printable-ish, kept short so many random queries actually match.
const candidateArb = fc.string({ minLength: 1, maxLength: 12 });
const candidatesArb = fc.array(candidateArb, { minLength: 0, maxLength: 30 });
// Arbitrary queries, including empty/whitespace-only cases.
const queryArb = fc.string({ minLength: 0, maxLength: 8 });

describe('Property 11: Fuzzy Ranking Monotonicity — rankFuzzy', () => {
  it('orders results by non-increasing score (results[0] is the maximum)', () => {
    fc.assert(
      fc.property(candidatesArb, queryArb, (candidates, query) => {
        const ranked = rankFuzzy(candidates, query, identity);
        for (let i = 1; i < ranked.length; i++) {
          expect(ranked[i - 1].score).toBeGreaterThanOrEqual(ranked[i].score);
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('returns only members of the input list, and for a non-empty query only fuzzy matches', () => {
    fc.assert(
      fc.property(candidatesArb, queryArb, (candidates, query) => {
        const ranked = rankFuzzy(candidates, query, identity);
        const trimmed = query.trim();
        for (const match of ranked) {
          // Subset: every returned item came from the input candidate list.
          expect(candidates).toContain(match.item);
          // For a non-empty query, fzf only returns subsequence matches.
          if (trimmed !== '') {
            expect(isSubsequence(trimmed, match.item)).toBe(true);
          }
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('returns all candidates in input order with score 0 for an empty/whitespace query', () => {
    const whitespaceQueryArb = fc.constantFrom('', ' ', '   ', '\t', ' \n ', '\t \t');
    fc.assert(
      fc.property(candidatesArb, whitespaceQueryArb, (candidates, query) => {
        const ranked = rankFuzzy(candidates, query, identity);
        expect(ranked.map((r) => r.item)).toEqual([...candidates]);
        for (const match of ranked) {
          expect(match.score).toBe(0);
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('never mutates the input candidate array', () => {
    fc.assert(
      fc.property(candidatesArb, queryArb, (candidates, query) => {
        const snapshot = [...candidates];
        rankFuzzy(candidates, query, identity);
        expect(candidates).toEqual(snapshot);
      }),
      { numRuns: RUNS }
    );
  });
});

describe('Property 11: Fuzzy Ranking Monotonicity — rankCommands (delegates to rankFuzzy)', () => {
  // Build Command objects from random titles; the runner is never invoked by ranking.
  const commandsArb = fc
    .array(fc.string({ minLength: 1, maxLength: 12 }), { minLength: 0, maxLength: 30 })
    .map((titles): Command[] =>
      titles.map((title, i) => ({ id: `cmd.${i}`, title, run: () => {} }))
    );

  it('orders commands by non-increasing score', () => {
    fc.assert(
      fc.property(commandsArb, queryArb, (commands, query) => {
        const ranked = rankCommands(commands, query);
        for (let i = 1; i < ranked.length; i++) {
          expect(ranked[i - 1].score).toBeGreaterThanOrEqual(ranked[i].score);
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('returns only registry members, matching command titles for a non-empty query', () => {
    fc.assert(
      fc.property(commandsArb, queryArb, (commands, query) => {
        const ranked = rankCommands(commands, query);
        const trimmed = query.trim();
        for (const match of ranked) {
          expect(commands).toContain(match.item);
          if (trimmed !== '') {
            expect(isSubsequence(trimmed, match.item.title)).toBe(true);
          }
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('returns all commands in registry order with score 0 for an empty query', () => {
    fc.assert(
      fc.property(commandsArb, (commands) => {
        const ranked = rankCommands(commands, '   ');
        expect(ranked.map((r) => r.item)).toEqual(commands);
        for (const match of ranked) {
          expect(match.score).toBe(0);
        }
      }),
      { numRuns: RUNS }
    );
  });
});
