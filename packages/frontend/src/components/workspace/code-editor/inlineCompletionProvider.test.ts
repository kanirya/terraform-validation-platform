import { describe, it, expect, vi } from 'vitest';
import type { CancellationToken } from 'monaco-editor';
import {
  buildCompletionRequest,
  cursorRange,
  toInlineCompletions,
  delayUnlessCancelled,
  createHclInlineCompletionsProvider,
  EMPTY_INLINE_COMPLETIONS,
} from './inlineCompletionProvider';

// Validates: Requirements 5.4, 5.5, 5.6, 5.7 — the inline-completions provider shapes the
// `/code/complete` request from the document + cursor, maps a completion string to ghost text, and
// returns no completion (leaving the document unchanged) on failure/empty/cancel.

/** A never-cancelled token. */
const liveToken = (): CancellationToken =>
  ({ isCancellationRequested: false, onCancellationRequested: () => ({ dispose() {} }) } as unknown as CancellationToken);

/** A pre-cancelled token. */
const cancelledToken = (): CancellationToken =>
  ({ isCancellationRequested: true, onCancellationRequested: () => ({ dispose() {} }) } as unknown as CancellationToken);

/** Minimal ITextModel stand-in exposing only getValue(). */
const modelWith = (text: string) => ({ getValue: () => text }) as any;

/** A cursor Position at the given 1-based line/column. */
const positionAt = (lineNumber: number, column: number) => ({ lineNumber, column }) as any;

const context = {} as any;

describe('buildCompletionRequest', () => {
  it('passes the document and 1-based cursor through unchanged', () => {
    expect(buildCompletionRequest('resource "aws_s3_bucket" "b" {}', 1, 12)).toEqual({
      document: 'resource "aws_s3_bucket" "b" {}',
      line: 1,
      column: 12,
    });
  });
});

describe('cursorRange', () => {
  it('produces a zero-width range at the cursor', () => {
    expect(cursorRange(3, 7)).toEqual({
      startLineNumber: 3,
      startColumn: 7,
      endLineNumber: 3,
      endColumn: 7,
    });
  });
});

describe('toInlineCompletions', () => {
  it('maps a non-empty completion to a single ghost-text item', () => {
    const range = cursorRange(2, 5);
    expect(toInlineCompletions('bucket = "x"', range)).toEqual({
      items: [{ insertText: 'bucket = "x"', range }],
    });
  });

  it('returns no items for empty/nullish completions', () => {
    const range = cursorRange(1, 1);
    expect(toInlineCompletions('', range)).toBe(EMPTY_INLINE_COMPLETIONS);
    expect(toInlineCompletions(null, range)).toBe(EMPTY_INLINE_COMPLETIONS);
    expect(toInlineCompletions(undefined, range)).toBe(EMPTY_INLINE_COMPLETIONS);
  });
});

describe('delayUnlessCancelled', () => {
  it('resolves true after the delay when not cancelled', async () => {
    await expect(delayUnlessCancelled(0, liveToken())).resolves.toBe(true);
  });

  it('resolves false immediately when the token is already cancelled', async () => {
    await expect(delayUnlessCancelled(1000, cancelledToken())).resolves.toBe(false);
  });
});

describe('createHclInlineCompletionsProvider', () => {
  it('shapes the request from the model + cursor and returns ghost text on success', async () => {
    const complete = vi.fn().mockResolvedValue({ completion: 'value = 1' });
    const provider = createHclInlineCompletionsProvider({
      getWorkspaceId: () => 'ws-42',
      complete,
      debounceMs: 0,
    });

    const result = await provider.provideInlineCompletions(
      modelWith('locals {\n  \n}'),
      positionAt(2, 3),
      context,
      liveToken()
    );

    expect(complete).toHaveBeenCalledWith('ws-42', {
      document: 'locals {\n  \n}',
      line: 2,
      column: 3,
    });
    expect(result).toEqual({
      items: [{ insertText: 'value = 1', range: cursorRange(2, 3) }],
    });
  });

  it('returns no completion (unchanged document) when the workspace id is missing', async () => {
    const complete = vi.fn();
    const provider = createHclInlineCompletionsProvider({
      getWorkspaceId: () => undefined,
      complete,
      debounceMs: 0,
    });

    const result = await provider.provideInlineCompletions(
      modelWith('x'),
      positionAt(1, 1),
      context,
      liveToken()
    );

    expect(complete).not.toHaveBeenCalled();
    expect(result).toEqual({ items: [] });
  });

  it('returns no completion when the backend returns an empty string', async () => {
    const provider = createHclInlineCompletionsProvider({
      getWorkspaceId: () => 'ws-1',
      complete: vi.fn().mockResolvedValue({ completion: '' }),
      debounceMs: 0,
    });

    const result = await provider.provideInlineCompletions(
      modelWith('x'),
      positionAt(1, 1),
      context,
      liveToken()
    );

    expect(result).toEqual({ items: [] });
  });

  it('returns no completion when the backend call rejects (Requirement 5.7)', async () => {
    const provider = createHclInlineCompletionsProvider({
      getWorkspaceId: () => 'ws-1',
      complete: vi.fn().mockRejectedValue(new Error('boom')),
      debounceMs: 0,
    });

    const result = await provider.provideInlineCompletions(
      modelWith('x'),
      positionAt(1, 1),
      context,
      liveToken()
    );

    expect(result).toEqual({ items: [] });
  });

  it('debounces: a cancelled token during the wait yields no request', async () => {
    const complete = vi.fn();
    const provider = createHclInlineCompletionsProvider({
      getWorkspaceId: () => 'ws-1',
      complete,
      debounceMs: 50,
    });

    const result = await provider.provideInlineCompletions(
      modelWith('x'),
      positionAt(1, 1),
      context,
      cancelledToken()
    );

    expect(complete).not.toHaveBeenCalled();
    expect(result).toEqual({ items: [] });
  });

  it('exposes a no-op freeInlineCompletions', () => {
    const provider = createHclInlineCompletionsProvider({ getWorkspaceId: () => 'ws-1' });
    expect(() => provider.freeInlineCompletions?.({ items: [] } as any)).not.toThrow();
  });
});
