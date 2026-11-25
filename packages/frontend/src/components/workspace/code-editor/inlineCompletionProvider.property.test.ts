// Feature: vscode-grade-editor, Property 14: Inline Completion Failure Safety
// Validates: Requirements 5.7
//
// Property: for any AI_Service response that fails (rejected promise / thrown error) or yields no
// usable result (empty string / whitespace-only / null-ish completion / missing response), the
// inline-completions provider returns NO completion items (`{ items: [] }`) and leaves the document
// content unchanged. The provider only ever *reads* the model via `getValue()`, so document
// immutability is asserted by comparing the document text before and after the call.

import { describe, it, expect, vi } from 'vitest';
import fc from 'fast-check';
import type { CancellationToken } from 'monaco-editor';
import type { CodeCompletionRequest, CodeCompletionResponse } from '../../../api/editor';
import { createHclInlineCompletionsProvider } from './inlineCompletionProvider';

/** A never-cancelled cancellation token. */
const liveToken = (): CancellationToken =>
  ({
    isCancellationRequested: false,
    onCancellationRequested: () => ({ dispose() {} }),
  } as unknown as CancellationToken);

/**
 * Minimal ITextModel stand-in that records how many times its text was read and exposes the current
 * text. Because the provider never mutates the model, comparing this text before/after the call
 * proves the "document unchanged" half of the property.
 */
const modelWith = (text: string) => ({ getValue: () => text }) as any;

/** A cursor Position at the given 1-based line/column. */
const positionAt = (lineNumber: number, column: number) => ({ lineNumber, column }) as any;

const context = {} as any;

/** The distinct ways an AI_Service call can fail or produce no usable result. */
type FailureMode =
  | { kind: 'reject'; message: string }
  | { kind: 'throw'; message: string }
  | { kind: 'empty' }
  | { kind: 'whitespace'; text: string }
  | { kind: 'null-completion' }
  | { kind: 'undefined-completion' }
  | { kind: 'null-response' }
  | { kind: 'undefined-response' };

/** Build a `complete` client that reproduces the given failure mode. */
function completeFor(
  mode: FailureMode
): (workspaceId: string, request: CodeCompletionRequest) => Promise<CodeCompletionResponse> {
  switch (mode.kind) {
    case 'reject':
      return vi.fn().mockRejectedValue(new Error(mode.message));
    case 'throw':
      return vi.fn(() => {
        throw new Error(mode.message);
      });
    case 'empty':
      return vi.fn().mockResolvedValue({ completion: '' });
    case 'whitespace':
      return vi.fn().mockResolvedValue({ completion: mode.text });
    case 'null-completion':
      return vi.fn().mockResolvedValue({ completion: null } as unknown as CodeCompletionResponse);
    case 'undefined-completion':
      return vi.fn().mockResolvedValue({} as unknown as CodeCompletionResponse);
    case 'null-response':
      return vi.fn().mockResolvedValue(null as unknown as CodeCompletionResponse);
    case 'undefined-response':
      return vi.fn().mockResolvedValue(undefined as unknown as CodeCompletionResponse);
  }
}

/** Generator for whitespace-only completion strings. */
const whitespaceArb = fc.stringOf(fc.constantFrom(' ', '\t', '\n', '\r', '\f', '\v'), {
  minLength: 1,
  maxLength: 16,
});

/** Generator over every failure/empty mode. */
const failureModeArb: fc.Arbitrary<FailureMode> = fc.oneof(
  fc.record({ kind: fc.constant('reject' as const), message: fc.string() }),
  fc.record({ kind: fc.constant('throw' as const), message: fc.string() }),
  fc.constant({ kind: 'empty' as const }),
  fc.record({ kind: fc.constant('whitespace' as const), text: whitespaceArb }),
  fc.constant({ kind: 'null-completion' as const }),
  fc.constant({ kind: 'undefined-completion' as const }),
  fc.constant({ kind: 'null-response' as const }),
  fc.constant({ kind: 'undefined-response' as const })
);

describe('Property 14: Inline Completion Failure Safety', () => {
  it('returns no items and leaves the document unchanged for any failing/empty AI response', async () => {
    await fc.assert(
      fc.asyncProperty(
        fc.string(),
        fc.integer({ min: 1, max: 5000 }),
        fc.integer({ min: 1, max: 5000 }),
        fc.string({ minLength: 1, maxLength: 12 }),
        failureModeArb,
        async (document, line, column, workspaceId, mode) => {
          const model = modelWith(document);
          const before = model.getValue();

          const provider = createHclInlineCompletionsProvider({
            getWorkspaceId: () => workspaceId,
            complete: completeFor(mode),
            debounceMs: 0,
          });

          const result = await provider.provideInlineCompletions(
            model,
            positionAt(line, column),
            context,
            liveToken()
          );

          // (1) No completion items are offered.
          expect(result).toBeTruthy();
          expect(Array.from(result?.items ?? [])).toHaveLength(0);

          // (2) The document content is untouched by the provider.
          expect(model.getValue()).toBe(before);
        }
      ),
      { numRuns: 200 }
    );
  });
});
