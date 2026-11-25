// Feature: vscode-grade-editor
// Validates: Requirements 5.4, 5.5, 5.6
//
// Example tests for the HCL inline (ghost-text) completions provider that complement the
// property-style coverage in `inlineCompletionProvider.test.ts`:
//   - 5.4: the provider is registered for the `hcl` language and, once registered, requests
//          completions when Monaco invokes it.
//   - 5.5: the provider calls the backend `/code/complete` endpoint (the real `completeCode`
//          api client, mocked here) with the document text + 1-based cursor context and surfaces
//          the returned text as a ghost-text `InlineCompletion` item.
//   - 5.6: the returned `InlineCompletion` item is well-formed for insertion at the cursor —
//          `insertText` is the completion text and `range` is a zero-width range anchored at the
//          cursor, so Monaco inserts the accepted ghost text exactly at the cursor position.

import { describe, it, expect, vi, beforeEach } from 'vitest';
import type { CancellationToken, languages } from 'monaco-editor';

// Mock the api client module so the provider's DEFAULT completion path (no injected `complete`)
// exercises the real `/code/complete` wiring rather than a hand-passed stub.
vi.mock('../../../api/editor', () => ({
  completeCode: vi.fn(),
}));

import { completeCode } from '../../../api/editor';
import { createHclInlineCompletionsProvider, cursorRange } from './inlineCompletionProvider';

const completeCodeMock = vi.mocked(completeCode);

/** A never-cancelled cancellation token. */
const liveToken = (): CancellationToken =>
  ({ isCancellationRequested: false, onCancellationRequested: () => ({ dispose() {} }) } as unknown as CancellationToken);

/** Minimal ITextModel stand-in exposing only getValue(). */
const modelWith = (text: string) => ({ getValue: () => text }) as any;

/** A cursor Position at the given 1-based line/column. */
const positionAt = (lineNumber: number, column: number) => ({ lineNumber, column }) as any;

const context = {} as any;

/**
 * Minimal Monaco `languages` stand-in that records inline-completion-provider registrations, so we
 * can assert the provider is registered against the `hcl` language selector (Requirement 5.4)
 * without pulling in the runtime `monaco-editor` package.
 */
function fakeMonaco() {
  const registered: Array<{ language: string; provider: languages.InlineCompletionsProvider }> = [];
  return {
    registered,
    languages: {
      registerInlineCompletionsProvider(
        language: string,
        provider: languages.InlineCompletionsProvider
      ) {
        registered.push({ language, provider });
        return { dispose: vi.fn() };
      },
    },
  };
}

beforeEach(() => {
  completeCodeMock.mockReset();
});

describe('HCL inline completions provider registration (Requirement 5.4)', () => {
  it('registers a provider for the `hcl` language that requests completions when invoked', async () => {
    const monaco = fakeMonaco();
    completeCodeMock.mockResolvedValue({ completion: 'region = "us-east-1"' });

    // Register exactly as MonacoEditor.tsx does.
    const provider = createHclInlineCompletionsProvider({
      getWorkspaceId: () => 'ws-77',
      debounceMs: 0,
    });
    monaco.languages.registerInlineCompletionsProvider('hcl', provider);

    // The provider is registered for HCL and only HCL.
    expect(monaco.registered).toHaveLength(1);
    expect(monaco.registered[0].language).toBe('hcl');
    const registered = monaco.registered[0].provider;
    expect(typeof registered.provideInlineCompletions).toBe('function');

    // When Monaco invokes the registered provider, it requests completions from the backend.
    const result = await registered.provideInlineCompletions(
      modelWith('provider "aws" {\n  \n}'),
      positionAt(2, 3),
      context,
      liveToken()
    );

    expect(completeCodeMock).toHaveBeenCalledTimes(1);
    expect((result as languages.InlineCompletions).items).toHaveLength(1);
  });
});

describe('HCL inline completions provider ghost-text mapping (Requirements 5.5, 5.6)', () => {
  it('calls /code/complete with document + cursor and returns the text as a ghost-text item', async () => {
    completeCodeMock.mockResolvedValue({ completion: 'instance_type = "t3.micro"' });

    const provider = createHclInlineCompletionsProvider({
      getWorkspaceId: () => 'ws-9',
      debounceMs: 0,
    });

    const document = 'resource "aws_instance" "web" {\n  \n}';
    const result = await provider.provideInlineCompletions(
      modelWith(document),
      positionAt(2, 3),
      context,
      liveToken()
    );

    // 5.5: the default provider wires straight to the `/code/complete` api client with the
    // document text and the 1-based cursor position.
    expect(completeCodeMock).toHaveBeenCalledWith('ws-9', {
      document,
      line: 2,
      column: 3,
    });

    // 5.5/5.6: the returned completion is surfaced as a single, well-formed ghost-text item.
    const items = (result as languages.InlineCompletions).items;
    expect(items).toHaveLength(1);
    expect(items[0].insertText).toBe('instance_type = "t3.micro"');
  });

  it('returns an item whose insertText + zero-width cursor range insert exactly at the cursor (5.6)', async () => {
    completeCodeMock.mockResolvedValue({ completion: 'bucket = "logs"' });

    const provider = createHclInlineCompletionsProvider({
      getWorkspaceId: () => 'ws-3',
      debounceMs: 0,
    });

    const result = await provider.provideInlineCompletions(
      modelWith('resource "aws_s3_bucket" "b" {\n  \n}'),
      positionAt(2, 3),
      context,
      liveToken()
    );

    const item = (result as languages.InlineCompletions).items[0];

    // insertText carries the accepted text verbatim.
    expect(item.insertText).toBe('bucket = "logs"');

    // The range is zero-width and anchored at the cursor (2,3): start === end === cursor, so
    // accepting the ghost text inserts it at the cursor without replacing any existing text.
    expect(item.range).toEqual(cursorRange(2, 3));
    const range = item.range!;
    expect(range.startLineNumber).toBe(range.endLineNumber);
    expect(range.startColumn).toBe(range.endColumn);
    expect(range.startLineNumber).toBe(2);
    expect(range.startColumn).toBe(3);
  });
});
