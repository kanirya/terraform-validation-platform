import { describe, it, expect } from 'vitest';
import {
  formatQueueBadge,
  replayOperations,
  type OfflineOperation,
} from './offlineQueue';

function op(id: number, type = `op-${id}`): OfflineOperation {
  return {
    id,
    operation_type: type,
    method: 'POST',
    url: `/api/v1/thing/${id}`,
    payload: '{}',
    status: 'pending',
    error: null,
    position: id,
    created_at: '2024-01-01T00:00:00Z',
  };
}

// Validates: Requirements 4.2, 4.3, 4.4
describe('replayOperations', () => {
  it('replays operations in FIFO order', async () => {
    const order: number[] = [];
    const marks: Array<{ id: number; success: boolean }> = [];
    const pending = [op(1), op(2), op(3)];

    await replayOperations(
      pending,
      async (o) => {
        order.push(o.id);
      },
      async (id, success) => {
        marks.push({ id, success });
      },
    );

    expect(order).toEqual([1, 2, 3]);
    expect(marks).toEqual([
      { id: 1, success: true },
      { id: 2, success: true },
      { id: 3, success: true },
    ]);
  });

  it('marks each success so the queue shrinks by exactly one per success', async () => {
    const pending = [op(1), op(2)];
    const summary = await replayOperations(
      pending,
      async () => {},
      async () => {},
    );
    expect(summary.succeeded).toBe(2);
    expect(summary.failed).toBe(0);
  });

  it('continues processing after a failure and marks the failed op', async () => {
    const attempted: number[] = [];
    const marked: Array<{ id: number; success: boolean; error?: string | null }> = [];
    const pending = [op(1), op(2), op(3)];

    const summary = await replayOperations(
      pending,
      async (o) => {
        attempted.push(o.id);
        if (o.id === 2) throw new Error('409 conflict');
      },
      async (id, success, error) => {
        marked.push({ id, success, error });
      },
    );

    // All three were attempted (failure did not block the rest — Req 4.4).
    expect(attempted).toEqual([1, 2, 3]);
    expect(summary.succeeded).toBe(2);
    expect(summary.failed).toBe(1);

    const failedMark = marked.find((m) => !m.success);
    expect(failedMark).toMatchObject({ id: 2, success: false });
    expect(failedMark?.error).toContain('409 conflict');
  });

  it('reports per-operation outcomes with error details', async () => {
    const pending = [op(1, 'run.trigger'), op(2, 'variable.update')];
    const summary = await replayOperations(
      pending,
      async (o) => {
        if (o.id === 1) throw new Error('boom');
      },
      async () => {},
    );

    expect(summary.outcomes).toHaveLength(2);
    expect(summary.outcomes[0]).toMatchObject({ success: false, error: 'boom' });
    expect(summary.outcomes[1]).toMatchObject({ success: true });
  });

  it('handles an empty queue', async () => {
    const summary = await replayOperations(
      [],
      async () => {},
      async () => {},
    );
    expect(summary).toEqual({ succeeded: 0, failed: 0, outcomes: [] });
  });
});

// Validates: Requirement 4.5
describe('formatQueueBadge', () => {
  it('hides the badge when nothing is queued', () => {
    expect(formatQueueBadge(0)).toBeNull();
    expect(formatQueueBadge(-1)).toBeNull();
  });

  it('shows the exact count up to 99', () => {
    expect(formatQueueBadge(1)).toBe('1');
    expect(formatQueueBadge(99)).toBe('99');
  });

  it('caps at 99+', () => {
    expect(formatQueueBadge(100)).toBe('99+');
    expect(formatQueueBadge(5000)).toBe('99+');
  });
});
