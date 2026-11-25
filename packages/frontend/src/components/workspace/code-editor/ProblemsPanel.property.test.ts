// Feature: vscode-grade-editor, Property 15: Problems Panel Completeness and Severity Counts
// Validates: Requirements 2.1, 2.4, 2.5
//
// Property (design doc, Property 15): *For any* set of LSP diagnostics and *any* set of extra
// (e.g. `terraform validate`) diagnostics, the Problems panel's merged list is exactly the
// multiset union of both inputs (every input diagnostic preserved, no additions), the per-severity
// counts computed over the merged list equal the actual number of diagnostics of each severity and
// sum to the merged length (Req 2.4), and every merged diagnostic exposes the severity/path/line/
// message fields the panel renders (Req 2.1).
//
// This exercises the pure helpers extracted from `ProblemsPanel.tsx` — `mergeDiagnostics`
// (the union+sort of the LSP set with the `terraform validate` / extra set, Req 2.5) and
// `formatSeveritySummary` — together with `countDiagnosticsBySeverity` from `DiagnosticsStore`.
// It renders no DOM (the frontend property tests are pure, matching the sibling
// virtualizedSelection / quickOpen suites); the merge/count logic is where completeness and the
// counts guarantee actually live.

import { describe, it, expect } from 'vitest';
import fc from 'fast-check';
import { mergeDiagnostics, formatSeveritySummary } from './ProblemsPanel';
import {
  countDiagnosticsBySeverity,
  type Diagnostic,
  type DiagnosticSeverity,
} from './DiagnosticsStore';

const RUNS = 200;

const SEVERITIES: DiagnosticSeverity[] = ['error', 'warning', 'info', 'hint'];

// ---------------------------------------------------------------------------
// Generators
// ---------------------------------------------------------------------------

/**
 * A single random diagnostic with random severity / path / line / column / message. The 1-based
 * `line`/`column` aliases mirror the `startLineNumber`/`startColumn` range start, exactly as the
 * DiagnosticsStore populates them, so the generated shape matches real diagnostics.
 */
const diagnosticArb: fc.Arbitrary<Diagnostic> = fc
  .record({
    severity: fc.constantFrom(...SEVERITIES),
    path: fc.string({ minLength: 1, maxLength: 24 }).map((s) => `/workspace/${s}.tf`),
    startLineNumber: fc.integer({ min: 1, max: 5000 }),
    startColumn: fc.integer({ min: 1, max: 200 }),
    endColumnDelta: fc.integer({ min: 0, max: 50 }),
    message: fc.string({ minLength: 0, maxLength: 80 }),
    source: fc.option(fc.constantFrom('terraform-ls', 'terraform validate'), { nil: undefined }),
  })
  .map((r): Diagnostic => ({
    uri: `file://${r.path}`,
    path: r.path,
    severity: r.severity,
    message: r.message,
    source: r.source,
    line: r.startLineNumber,
    column: r.startColumn,
    startLineNumber: r.startLineNumber,
    startColumn: r.startColumn,
    endLineNumber: r.startLineNumber,
    endColumn: r.startColumn + r.endColumnDelta,
  }));

const diagnosticListArb = fc.array(diagnosticArb, { maxLength: 60 });

/** A multiset key capturing the full identity of a diagnostic (order-independent). */
function multisetKey(d: Diagnostic): string {
  return JSON.stringify([
    d.uri,
    d.path,
    d.severity,
    d.message,
    d.source ?? null,
    d.startLineNumber,
    d.startColumn,
    d.endLineNumber,
    d.endColumn,
  ]);
}

/** Build a {key -> count} multiset from a diagnostic list. */
function toMultiset(diags: readonly Diagnostic[]): Map<string, number> {
  const m = new Map<string, number>();
  for (const d of diags) {
    const k = multisetKey(d);
    m.set(k, (m.get(k) ?? 0) + 1);
  }
  return m;
}

// ---------------------------------------------------------------------------
// Properties
// ---------------------------------------------------------------------------

describe('Property 15: Problems Panel Completeness and Severity Counts', () => {
  it('merged list is exactly the multiset union of the LSP and extra diagnostics (Req 2.5)', () => {
    fc.assert(
      fc.property(diagnosticListArb, diagnosticListArb, (lsp, extra) => {
        const merged = mergeDiagnostics(lsp, extra);

        // Length is the sum — no diagnostic dropped and none invented.
        expect(merged.length).toBe(lsp.length + extra.length);

        // The merged multiset equals the union of the two input multisets.
        const expected = toMultiset([...lsp, ...extra]);
        const actual = toMultiset(merged);
        expect(actual.size).toBe(expected.size);
        for (const [k, count] of expected) {
          expect(actual.get(k)).toBe(count);
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('per-severity counts match the merged list and sum to its length (Req 2.4)', () => {
    fc.assert(
      fc.property(diagnosticListArb, diagnosticListArb, (lsp, extra) => {
        const merged = mergeDiagnostics(lsp, extra);
        const counts = countDiagnosticsBySeverity(merged);

        // Each severity count equals the actual number of diagnostics of that severity.
        for (const severity of SEVERITIES) {
          const actual = merged.filter((d) => d.severity === severity).length;
          expect(counts[severity]).toBe(actual);
        }

        // The four severity counts sum to the merged length, as does `total`.
        const sum = counts.error + counts.warning + counts.info + counts.hint;
        expect(sum).toBe(merged.length);
        expect(counts.total).toBe(merged.length);

        // The header summary reflects those exact counts (Req 2.4 display).
        expect(formatSeveritySummary(counts)).toBe(
          `${counts.error} Errors, ${counts.warning} Warnings, ${counts.info} Info, ${counts.hint} Hints`
        );
      }),
      { numRuns: RUNS }
    );
  });

  it('every merged diagnostic exposes severity, path, line, and message fields (Req 2.1)', () => {
    fc.assert(
      fc.property(diagnosticListArb, diagnosticListArb, (lsp, extra) => {
        const merged = mergeDiagnostics(lsp, extra);
        for (const d of merged) {
          expect(SEVERITIES).toContain(d.severity);
          expect(typeof d.path).toBe('string');
          expect(d.path.length).toBeGreaterThan(0);
          expect(typeof d.line).toBe('number');
          expect(Number.isFinite(d.line)).toBe(true);
          expect(typeof d.column).toBe('number');
          expect(typeof d.message).toBe('string');
        }
      }),
      { numRuns: RUNS }
    );
  });
});
