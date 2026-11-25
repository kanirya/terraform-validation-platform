import { describe, it, expect } from 'vitest';
import { acceptAiDiff, rejectAiDiff, applyAiDiffDecision, type TabDiffState } from './aiDiff';

describe('aiDiff state transitions', () => {
  const base: TabDiffState = { content: 'current', savedContent: 'saved', isDirty: true };

  it('accept applies modified content and marks dirty when it differs from saved', () => {
    const next = acceptAiDiff({ ...base }, 'suggestion');
    expect(next.content).toBe('suggestion');
    expect(next.isDirty).toBe(true);
  });

  it('accept marks not-dirty when modified equals saved content', () => {
    const next = acceptAiDiff({ content: 'x', savedContent: 'saved', isDirty: true }, 'saved');
    expect(next.content).toBe('saved');
    expect(next.isDirty).toBe(false);
  });

  it('reject leaves content and dirty state unchanged', () => {
    const next = rejectAiDiff({ ...base });
    expect(next.content).toBe('current');
    expect(next.isDirty).toBe(true);
  });

  it('accept does not mutate the input state', () => {
    const input: TabDiffState = { ...base };
    acceptAiDiff(input, 'suggestion');
    expect(input.content).toBe('current');
  });

  it('dispatch routes accept and reject decisions', () => {
    expect(applyAiDiffDecision({ ...base }, 'accept', 'mod').content).toBe('mod');
    expect(applyAiDiffDecision({ ...base }, 'reject', 'mod').content).toBe('current');
  });
});
