import { describe, it, expect } from 'vitest';
import { countDiagnosticsBySeverity, type Diagnostic } from './DiagnosticsStore';
import { mergeDiagnostics, formatSeveritySummary } from './ProblemsPanel';

// Validates: Requirements 2.1, 2.4, 2.5 (union of LSP + validate diagnostics, ordering, and
// per-severity counts). These cover the pure merge/sort/count helpers behind the Problems panel.

const diag = (over: Partial<Diagnostic> = {}): Diagnostic => {
  const startLineNumber = over.startLineNumber ?? over.line ?? 1;
  const startColumn = over.startColumn ?? over.column ?? 1;
  return {
    uri: 'file:///workspace/main.tf',
    path: '/workspace/main.tf',
    severity: 'error',
    message: 'something is wrong',
    line: startLineNumber,
    column: startColumn,
    startLineNumber,
    startColumn,
    endLineNumber: startLineNumber,
    endColumn: startColumn + 1,
    ...over,
    // keep line/column aligned with start* even if only start* was provided
    ...(over.line == null ? { line: startLineNumber } : {}),
    ...(over.column == null ? { column: startColumn } : {}),
  };
};

describe('mergeDiagnostics', () => {
  it('returns the LSP diagnostics unchanged (but sorted) when no extras are given', () => {
    const lsp = [diag({ path: '/workspace/b.tf' }), diag({ path: '/workspace/a.tf' })];
    const merged = mergeDiagnostics(lsp);
    expect(merged).toHaveLength(2);
    expect(merged.map((d) => d.path)).toEqual(['/workspace/a.tf', '/workspace/b.tf']);
  });

  it('produces the union (every diagnostic from both sources) — Requirement 2.5', () => {
    const lsp = [diag({ path: '/workspace/a.tf', message: 'lsp-a' })];
    const extra = [
      diag({ path: '/workspace/a.tf', message: 'validate-a', source: 'terraform validate' }),
      diag({ path: '/workspace/c.tf', message: 'validate-c', source: 'terraform validate' }),
    ];
    const merged = mergeDiagnostics(lsp, extra);
    expect(merged).toHaveLength(3);
    expect(merged.map((d) => d.message).sort()).toEqual(['lsp-a', 'validate-a', 'validate-c']);
  });

  it('orders by path, then line, then column, then severity', () => {
    const merged = mergeDiagnostics(
      [
        diag({ path: '/workspace/b.tf', startLineNumber: 1, startColumn: 1 }),
        diag({ path: '/workspace/a.tf', startLineNumber: 5, startColumn: 2 }),
      ],
      [
        diag({ path: '/workspace/a.tf', startLineNumber: 5, startColumn: 1, severity: 'warning' }),
        diag({ path: '/workspace/a.tf', startLineNumber: 2, startColumn: 9 }),
        diag({
          path: '/workspace/a.tf',
          startLineNumber: 5,
          startColumn: 1,
          severity: 'error',
        }),
      ]
    );
    expect(
      merged.map((d) => `${d.path.split('/').pop()}:${d.startLineNumber}:${d.startColumn}:${d.severity}`)
    ).toEqual([
      'a.tf:2:9:error',
      'a.tf:5:1:error', // error sorts before warning at the same position
      'a.tf:5:1:warning',
      'a.tf:5:2:error',
      'b.tf:1:1:error',
    ]);
  });

  it('does not mutate its inputs', () => {
    const lsp = [diag({ path: '/workspace/b.tf' })];
    const extra = [diag({ path: '/workspace/a.tf' })];
    const lspCopy = [...lsp];
    const extraCopy = [...extra];
    mergeDiagnostics(lsp, extra);
    expect(lsp).toEqual(lspCopy);
    expect(extra).toEqual(extraCopy);
  });
});

describe('countDiagnosticsBySeverity over merged diagnostics', () => {
  it('per-severity counts equal the number of each severity and sum to the total — Requirement 2.4', () => {
    const merged = mergeDiagnostics(
      [diag({ severity: 'error' }), diag({ severity: 'warning' })],
      [diag({ severity: 'error' }), diag({ severity: 'info' }), diag({ severity: 'hint' })]
    );
    const counts = countDiagnosticsBySeverity(merged);
    expect(counts).toEqual({ error: 2, warning: 1, info: 1, hint: 1, total: 5 });
    expect(counts.error + counts.warning + counts.info + counts.hint).toBe(counts.total);
    expect(counts.total).toBe(merged.length);
  });

  it('reports all-zero counts for an empty diagnostic set', () => {
    const counts = countDiagnosticsBySeverity(mergeDiagnostics([], []));
    expect(counts).toEqual({ error: 0, warning: 0, info: 0, hint: 0, total: 0 });
  });
});

describe('formatSeveritySummary', () => {
  it('renders a human-readable severity breakdown', () => {
    expect(
      formatSeveritySummary({ error: 2, warning: 1, info: 0, hint: 3, total: 6 })
    ).toBe('2 Errors, 1 Warnings, 0 Info, 3 Hints');
  });
});
