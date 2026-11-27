import { describe, expect, it } from 'vitest';
import type { AgentEvent } from '../../../api/agent';
import { buildTimeline, diffLineKind, diffStats, mergeEvents, summarizeArgs } from './agentTimeline';

const ev = (seq: number, type: string, extra: Partial<AgentEvent> = {}): AgentEvent => ({
  seq,
  type,
  timestamp: '2026-11-27T10:00:00Z',
  isError: false,
  ...extra,
});

describe('buildTimeline', () => {
  it('pairs tool calls with their results', () => {
    const items = buildTimeline([
      ev(1, 'user', { text: 'hi' }),
      ev(2, 'tool_call', { tool: 'read_file', toolCallId: 'c1', arguments: '{"path":"main.tf"}' }),
      ev(3, 'tool_result', { tool: 'read_file', toolCallId: 'c1', result: 'content' }),
      ev(4, 'assistant', { text: 'done' }),
    ]);
    expect(items.map(i => i.kind)).toEqual(['user', 'tool', 'assistant']);
    const tool = items[1];
    expect(tool.kind === 'tool' && tool.result?.result).toBe('content');
  });

  it('marks only the current approval as pending and merges decisions', () => {
    const events = [
      ev(1, 'approval_required', { approvalId: 'a1', text: 'Edit main.tf' }),
      ev(2, 'approval_resolved', { approvalId: 'a1', text: 'Approved' }),
      ev(3, 'approval_required', { approvalId: 'a2', text: 'Apply' }),
    ];
    const items = buildTimeline(events, 'a2');
    expect(items).toHaveLength(2);
    expect(items[0].kind === 'approval' && items[0].pending).toBe(false);
    expect(items[0].kind === 'approval' && items[0].resolution?.text).toBe('Approved');
    expect(items[1].kind === 'approval' && items[1].pending).toBe(true);
  });

  it('marks reverted changes', () => {
    const items = buildTimeline([
      ev(1, 'change', { changeId: 'x', text: 'Edited main.tf', diff: '+a' }),
      ev(2, 'change_reverted', { changeId: 'x', text: 'Restored main.tf.' }),
    ]);
    expect(items[0].kind === 'change' && items[0].reverted).toBe(true);
    expect(items[1].kind).toBe('note');
  });
});

describe('helpers', () => {
  it('summarizes arguments per tool', () => {
    expect(summarizeArgs('edit_file', '{"path":"main.tf","old_text":"a"}')).toBe('main.tf');
    expect(summarizeArgs('terraform_import', '{"address":"aws_s3_bucket.b","id":"bkt"}')).toBe('aws_s3_bucket.b ← bkt');
    expect(summarizeArgs('search_files', '{"query":"aws_vpc","file_extension":".tf"}')).toBe('"aws_vpc" in *.tf');
    expect(summarizeArgs('read_file', 'not json')).toBe('');
  });

  it('classifies diff lines and counts changes', () => {
    const diff = '--- a/main.tf\n+++ b/main.tf\n@@ -1,2 +1,2 @@\n a\n-b\n+c\n+d';
    expect(diffLineKind('@@ -1 +1 @@')).toBe('hunk');
    expect(diffLineKind('+++ b/x')).toBe('meta');
    expect(diffStats(diff)).toEqual({ added: 2, removed: 1 });
  });

  it('merges polled events without duplicates', () => {
    const merged = mergeEvents([ev(1, 'user'), ev(2, 'assistant')], [ev(2, 'assistant'), ev(3, 'done')]);
    expect(merged.map(e => e.seq)).toEqual([1, 2, 3]);
  });
});
