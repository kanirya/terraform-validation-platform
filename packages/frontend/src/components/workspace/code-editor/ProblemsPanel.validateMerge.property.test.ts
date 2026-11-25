// Feature: platform-hardening, Property 19: Validate diagnostic shape (frontend merge)
// Validates: Requirements 19.2, 19.3
//
// Requirement 19.2 says each Validate_Diagnostic is shaped to match the frontend `Diagnostic`
// contract consumed by the Problems panel's `extraDiagnostics` prop; Requirement 19.3 says the
// frontend supplies those validate diagnostics to the Problems panel through that prop. IDE.tsx
// hands the endpoint payload straight to `<ProblemsPanel extraDiagnostics={validateDiagnostics} />`,
// where `mergeDiagnostics` unions it with the LSP set — so the frontend half of Property 19 lives
// in that merge.
//
// Property: *for any* set of LSP diagnostics and *any* set of `terraform validate`
// (`extraDiagnostics`) diagnostics, `mergeDiagnostics`:
//   (a) loses nothing — the result is exactly the multiset union of both inputs,
//   (b) preserves every diagnostic's shape/fields, including the contract invariants
//       `line === startLineNumber` and `column === startColumn` that the panel navigates by,
//   (c) is stable/idempotent — identical inputs produce an identical result, re-merging the merged
//       list is a fixed point, and the inputs are never mutated.
//
// The extra set is generated as the api-layer `ValidateDiagnostic` type (the validate endpoint's
// response element) and passed where a panel `Diagnostic` is expected, so the test also pins the
// structural compatibility asserted by Requirement 19.2 at compile time.

import { describe, it, expect } from 'vitest';
import fc from 'fast-check';
import { mergeDiagnostics } from './ProblemsPanel';
import type { Diagnostic, DiagnosticSeverity } from './DiagnosticsStore';
import type { ValidateDiagnostic } from '../../../api/editor';

const RUNS = 200;

const SEVERITIES: DiagnosticSeverity[] = ['error', 'warning', 'info', 'hint'];

/** Every field the panel reads off a diagnostic; used for exact shape comparison. */
const DIAGNOSTIC_FIELDS = [
  'uri',
  'path',
  'severity',
  'message',
  'source',
  'line',
  'column',
  'startLineNumber',
  'startColumn',
  'endLineNumber',
  'endColumn',
] as const;

// ---------------------------------------------------------------------------
// Generators
// ---------------------------------------------------------------------------

/**
 * A `terraform validate` diagnostic exactly as the endpoint returns it (Requirement 19.2):
 * `line`/`column` are 1-based aliases of the range start, so they are always generated from the
 * same source values as `startLineNumber`/`startColumn`.
 */
const validateDiagnosticArb: fc.Arbitrary<ValidateDiagnostic> = fc
  .record({
    name: fc.string({ minLength: 1, maxLength: 20 }),
    severity: fc.constantFrom(...SEVERITIES),
    startLineNumber: fc.integer({ min: 1, max: 10_000 }),
    startColumn: fc.integer({ min: 1, max: 500 }),
    lineSpan: fc.integer({ min: 0, max: 40 }),
    columnSpan: fc.integer({ min: 1, max: 80 }),
    message: fc.string({ maxLength: 120 }),
    source: fc.option(fc.constantFrom('terraform validate', 'terraform-ls'), { nil: undefined }),
  })
  .map((r): ValidateDiagnostic => {
    const path = `/workspace/${r.name}.tf`;
    return {
      uri: `file://${path}`,
      path,
      severity: r.severity,
      message: r.message,
      source: r.source,
      line: r.startLineNumber,
      column: r.startColumn,
      startLineNumber: r.startLineNumber,
      startColumn: r.startColumn,
      endLineNumber: r.startLineNumber + r.lineSpan,
      endColumn: r.startColumn + r.columnSpan,
    };
  });

/** LSP diagnostics share the same contract, so the same generator serves both sources. */
const lspDiagnosticArb: fc.Arbitrary<Diagnostic> = validateDiagnosticArb;

const lspListArb = fc.array(lspDiagnosticArb, { maxLength: 40 });
const validateListArb = fc.array(validateDiagnosticArb, { maxLength: 40 });

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

/** Full-identity key for a diagnostic, so equality is order-independent and field-complete. */
function identityKey(d: Diagnostic): string {
  return JSON.stringify(DIAGNOSTIC_FIELDS.map((f) => d[f] ?? null));
}

function toMultiset(diags: readonly Diagnostic[]): Map<string, number> {
  const counts = new Map<string, number>();
  for (const d of diags) {
    const key = identityKey(d);
    counts.set(key, (counts.get(key) ?? 0) + 1);
  }
  return counts;
}

function expectSameMultiset(actual: readonly Diagnostic[], expected: readonly Diagnostic[]): void {
  const a = toMultiset(actual);
  const b = toMultiset(expected);
  expect(a.size).toBe(b.size);
  for (const [key, count] of b) {
    expect(a.get(key)).toBe(count);
  }
}

// ---------------------------------------------------------------------------
// Properties
// ---------------------------------------------------------------------------

describe('Property 19: Validate diagnostic shape (frontend merge)', () => {
  it('loses no diagnostic: the merge is the multiset union of the LSP and validate sets (Req 19.3)', () => {
    fc.assert(
      fc.property(lspListArb, validateListArb, (lsp, validate) => {
        // `extraDiagnostics` is typed `readonly Diagnostic[]`; passing the api-layer
        // ValidateDiagnostic list here is the Requirement 19.2 shape contract, checked by tsc.
        const extra: readonly Diagnostic[] = validate;
        const merged = mergeDiagnostics(lsp, extra);

        expect(merged.length).toBe(lsp.length + validate.length);
        expectSameMultiset(merged, [...lsp, ...validate]);

        // Every validate diagnostic in particular reaches the panel's list.
        const mergedCounts = toMultiset(merged);
        for (const [key, count] of toMultiset(validate)) {
          expect(mergedCounts.get(key)).toBeGreaterThanOrEqual(count);
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('preserves each diagnostic shape, including line === startLineNumber and column === startColumn (Req 19.2)', () => {
    fc.assert(
      fc.property(lspListArb, validateListArb, (lsp, validate) => {
        const merged = mergeDiagnostics(lsp, validate);

        // Each merged entry is the *same object graph* as one of the inputs, field for field, and
        // carries no extra keys — the merge reshapes nothing.
        const inputs = new Map<string, Diagnostic>();
        for (const d of [...lsp, ...validate]) inputs.set(identityKey(d), d);

        for (const d of merged) {
          const original = inputs.get(identityKey(d));
          expect(original).toBeDefined();
          for (const field of DIAGNOSTIC_FIELDS) {
            expect(d[field]).toBe(original![field]);
          }
          expect(Object.keys(d).sort()).toEqual(Object.keys(original!).sort());

          // Contract invariants the panel navigates by (title/onOpenFile use line/column).
          expect(d.line).toBe(d.startLineNumber);
          expect(d.column).toBe(d.startColumn);
          expect(d.line).toBeGreaterThanOrEqual(1);
          expect(d.column).toBeGreaterThanOrEqual(1);
          expect(SEVERITIES).toContain(d.severity);
          expect(typeof d.message).toBe('string');
          expect(d.uri).toBe(`file://${d.path}`);
          expect(d.endLineNumber).toBeGreaterThanOrEqual(d.startLineNumber);
        }
      }),
      { numRuns: RUNS }
    );
  });

  it('is stable and idempotent for the same inputs, and never mutates them (Req 19.3)', () => {
    fc.assert(
      fc.property(lspListArb, validateListArb, (lsp, validate) => {
        const lspSnapshot = [...lsp];
        const validateSnapshot = [...validate];

        const first = mergeDiagnostics(lsp, validate);
        const second = mergeDiagnostics(lsp, validate);

        // Deterministic: identical inputs yield an identical ordered result.
        expect(second.map(identityKey)).toEqual(first.map(identityKey));

        // Fixed point: re-merging the merged list adds/reorders nothing.
        const remerged = mergeDiagnostics(first, []);
        expect(remerged.map(identityKey)).toEqual(first.map(identityKey));
        expect(mergeDiagnostics(first).map(identityKey)).toEqual(first.map(identityKey));

        // Inputs untouched — the panel's props/store snapshot survive the merge.
        expect(lsp).toEqual(lspSnapshot);
        expect(validate).toEqual(validateSnapshot);
      }),
      { numRuns: RUNS }
    );
  });
});
