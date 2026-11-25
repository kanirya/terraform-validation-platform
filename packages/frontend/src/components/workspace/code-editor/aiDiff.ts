/**
 * Pure state-transition helpers for accepting/rejecting an AI suggestion shown in the Monaco
 * `DiffEditor` (task 18.1). The AI panel in `IDE.tsx` renders the active tab's current content
 * (the diff's `original` side) against the AI suggestion (the `modified` side); the user then
 * accepts or rejects it.
 *
 * The decision logic is factored out here as pure functions — free of React, Monaco, and any I/O —
 * so it can be unit- and property-tested in isolation (task 18.2 / Property 13).
 *
 * Behavior (Requirements 5.2, 5.3):
 *   - Accept: set the active tab's content to the `modified` suggestion and mark the tab dirty iff
 *     the modified content differs from the saved (last-persisted) content.
 *   - Reject: leave the active tab's content (and dirty state) unchanged.
 */

/** The subset of an editor tab's state that an AI diff decision transforms. */
export interface TabDiffState {
  /** The active tab's current (possibly unsaved) editor content. */
  content: string;
  /** The last-saved/original content, used to derive dirty state. */
  savedContent: string;
  /** Whether {@link content} currently differs from {@link savedContent}. */
  isDirty: boolean;
}

/** A user's decision on an AI suggestion shown in the diff editor. */
export type AiDiffDecision = 'accept' | 'reject';

/**
 * Apply an accepted AI suggestion: replace the tab content with `modified` and recompute the
 * dirty flag against the saved content (Requirement 5.2). Returns a new object; the input is not
 * mutated.
 */
export function acceptAiDiff(tab: TabDiffState, modified: string): TabDiffState {
  return { ...tab, content: modified, isDirty: modified !== tab.savedContent };
}

/**
 * Reject an AI suggestion: the tab's content and dirty state are left exactly as they were
 * (Requirement 5.3). Returns the input state unchanged.
 */
export function rejectAiDiff(tab: TabDiffState): TabDiffState {
  return tab;
}

/**
 * Dispatch an AI diff {@link AiDiffDecision} to the matching transition. `modified` is the AI
 * suggestion applied on accept and ignored on reject.
 */
export function applyAiDiffDecision(
  tab: TabDiffState,
  decision: AiDiffDecision,
  modified: string
): TabDiffState {
  return decision === 'accept' ? acceptAiDiff(tab, modified) : rejectAiDiff(tab);
}
