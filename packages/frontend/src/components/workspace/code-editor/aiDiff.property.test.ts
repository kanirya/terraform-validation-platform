// Feature: vscode-grade-editor, Property 13: AI Diff Apply/Reject Correctness
// Validates: Requirements 5.2, 5.3
//
// Over arbitrary tab states (random content/savedContent/isDirty) and arbitrary AI suggestions:
//   - Accept (Requirement 5.2): the tab's content becomes the `modified` suggestion and the dirty
//     flag is recomputed as `modified !== savedContent`.
//   - Reject (Requirement 5.3): the tab is returned exactly as-is — content and dirty state
//     unchanged.

import { describe, it, expect } from 'vitest';
import fc from 'fast-check';
import { acceptAiDiff, rejectAiDiff, type TabDiffState } from './aiDiff';

/** Arbitrary editor-tab state with independently generated content, saved content, and dirty flag. */
const tabArb: fc.Arbitrary<TabDiffState> = fc.record({
  content: fc.string(),
  savedContent: fc.string(),
  isDirty: fc.boolean(),
});

describe('Property 13: AI Diff Apply/Reject Correctness', () => {
  it('accept sets content to the suggestion and dirty = (modified !== savedContent)', () => {
    fc.assert(
      fc.property(tabArb, fc.string(), (tab, modified) => {
        const result = acceptAiDiff(tab, modified);
        expect(result.content).toBe(modified);
        expect(result.isDirty).toBe(modified !== tab.savedContent);
        // savedContent is the persistence baseline and must be preserved across an accept.
        expect(result.savedContent).toBe(tab.savedContent);
      }),
      { numRuns: 200 }
    );
  });

  it('reject leaves content and dirty state unchanged (deep-equals the input tab)', () => {
    fc.assert(
      fc.property(tabArb, (tab) => {
        const result = rejectAiDiff(tab);
        expect(result).toEqual(tab);
        expect(result.content).toBe(tab.content);
        expect(result.isDirty).toBe(tab.isDirty);
      }),
      { numRuns: 200 }
    );
  });
});
