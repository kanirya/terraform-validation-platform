/**
 * HCL inline (ghost-text) completion provider factory.
 *
 * Task 18.3: the frontend registers a Monaco `InlineCompletionsProvider` for `hcl` that debounces
 * rapid typing, calls the backend `POST /api/v1/workspaces/{id}/code/complete` endpoint (via
 * {@link completeCode}) with the document + cursor context, and surfaces the returned text as a
 * ghost-text `InlineCompletion`. The editor already sets `inlineSuggest: { enabled: true }`
 * (Requirements 5.4, 5.5, 5.6).
 *
 * Failure safety (Requirement 5.7): on any error, empty completion, missing workspace id, or a
 * cancelled request the provider returns `{ items: [] }` so the document is never altered.
 *
 * This module is intentionally free of any runtime `monaco-editor` dependency (types only) so the
 * request-shaping and empty-handling logic can be unit-tested in isolation.
 */

import type { languages, editor as MonacoEditorNS, Position, IRange, CancellationToken } from 'monaco-editor';
import { completeCode, type CodeCompletionRequest, type CodeCompletionResponse } from '../../../api/editor';

/** Default debounce (ms) applied before contacting the backend, so typing doesn't spam it. */
export const DEFAULT_INLINE_COMPLETION_DEBOUNCE_MS = 300;

/** An empty inline-completions result — the safe, document-preserving response. */
export const EMPTY_INLINE_COMPLETIONS: languages.InlineCompletions = { items: [] };

export interface HclInlineCompletionsProviderDeps {
  /**
   * Resolves the active workspace id at request time (read lazily so the provider stays correct
   * if the surrounding editor's workspace changes). When it returns `undefined`/empty, the
   * provider yields no completions.
   */
  getWorkspaceId: () => string | undefined;
  /** Injectable completion client (defaults to {@link completeCode}); overridden in tests. */
  complete?: (workspaceId: string, request: CodeCompletionRequest) => Promise<CodeCompletionResponse>;
  /** Debounce window in ms. Defaults to {@link DEFAULT_INLINE_COMPLETION_DEBOUNCE_MS}. */
  debounceMs?: number;
}

/**
 * Shape the `/code/complete` request payload from the document text and a 1-based cursor position.
 * Monaco `Position` uses 1-based line/column, which matches the backend contract, so the values
 * pass through unchanged.
 */
export function buildCompletionRequest(
  document: string,
  line: number,
  column: number
): CodeCompletionRequest {
  return { document, line, column };
}

/** A zero-width range anchored at the cursor, used so the completion renders as ghost text. */
export function cursorRange(line: number, column: number): IRange {
  return { startLineNumber: line, startColumn: column, endLineNumber: line, endColumn: column };
}

/**
 * Map a completion string into a Monaco `InlineCompletions` result. Nullish, empty, or
 * whitespace-only completions map to `{ items: [] }` (Requirement 5.7 — a request that "returns no
 * result" yields no completion), otherwise a single ghost-text item inserted at {@link range}.
 */
export function toInlineCompletions(
  completion: string | null | undefined,
  range: IRange
): languages.InlineCompletions {
  if (!completion || completion.trim() === '') return EMPTY_INLINE_COMPLETIONS;
  return { items: [{ insertText: completion, range }] };
}

/**
 * Await `ms` milliseconds, resolving `true` if the wait completed and `false` if it was cancelled
 * via the supplied {@link CancellationToken}. Monaco cancels the previous request's token whenever
 * a newer inline-completion request starts, so honoring the token here yields effective debouncing:
 * only the most recent keystroke's timer survives to contact the backend.
 */
export function delayUnlessCancelled(ms: number, token?: CancellationToken): Promise<boolean> {
  return new Promise<boolean>((resolve) => {
    if (token?.isCancellationRequested) {
      resolve(false);
      return;
    }
    const timer = setTimeout(() => resolve(!token?.isCancellationRequested), ms);
    token?.onCancellationRequested(() => {
      clearTimeout(timer);
      resolve(false);
    });
  });
}

/**
 * Create the `hcl` inline-completions provider. The returned object is shaped to Monaco's
 * `languages.InlineCompletionsProvider`; register it via
 * `monaco.languages.registerInlineCompletionsProvider('hcl', provider)`.
 */
export function createHclInlineCompletionsProvider(
  deps: HclInlineCompletionsProviderDeps
): languages.InlineCompletionsProvider {
  const complete = deps.complete ?? completeCode;
  const debounceMs = deps.debounceMs ?? DEFAULT_INLINE_COMPLETION_DEBOUNCE_MS;

  return {
    async provideInlineCompletions(
      model: MonacoEditorNS.ITextModel,
      position: Position,
      _context: languages.InlineCompletionContext,
      token: CancellationToken
    ): Promise<languages.InlineCompletions> {
      const workspaceId = deps.getWorkspaceId();
      if (!workspaceId) return EMPTY_INLINE_COMPLETIONS;

      // Debounce: bail out if a newer request superseded this one during the wait.
      const proceed = await delayUnlessCancelled(debounceMs, token);
      if (!proceed) return EMPTY_INLINE_COMPLETIONS;

      const request = buildCompletionRequest(
        model.getValue(),
        position.lineNumber,
        position.column
      );

      try {
        const response = await complete(workspaceId, request);
        if (token.isCancellationRequested) return EMPTY_INLINE_COMPLETIONS;
        return toInlineCompletions(response?.completion, cursorRange(position.lineNumber, position.column));
      } catch {
        // Requirement 5.7: any failure leaves the document unchanged.
        return EMPTY_INLINE_COMPLETIONS;
      }
    },

    // No cached resources to release — the provider allocates nothing per request.
    freeInlineCompletions(): void {
      /* no-op */
    },
  };
}
