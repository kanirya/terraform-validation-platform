import { fetchApi } from './http';

/**
 * Frontend access to the desktop offline queue (Requirement 4).
 *
 * The queue itself lives in the Tauri Rust backend
 * (`packages/desktop/src-tauri/src/offline_queue.rs`). These helpers invoke the
 * corresponding Tauri commands when the app runs inside the desktop shell and
 * degrade to no-ops on the web, so the same React code runs in both contexts.
 *
 * Responsibilities covered here:
 *   - 4.1 enqueue write operations while offline
 *   - 4.2 replay pending operations in FIFO order
 *   - 4.3 remove succeeded operations
 *   - 4.4 mark failures and continue with the rest
 *   - 4.5 expose pending count for the header badge
 *   - 4.6 list / reorder / cancel operations
 */

/** A single queued write operation, mirrors the Rust `QueuedOperation`. */
export interface OfflineOperation {
  id: number;
  operation_type: string;
  method: string;
  url: string;
  payload: string;
  status: string;
  error: string | null;
  position: number;
  created_at: string;
}

/** True when running inside the Tauri desktop shell. */
export function isDesktop(): boolean {
  return typeof window !== 'undefined' && !!(window as any).__TAURI_INTERNALS__;
}

/** Lazily resolve Tauri's `invoke`, returning null on the web. */
async function getInvoke(): Promise<(<T>(cmd: string, args?: Record<string, unknown>) => Promise<T>) | null> {
  if (!isDesktop()) return null;
  try {
    const mod = await import('@tauri-apps/api/core');
    return mod.invoke as <T>(cmd: string, args?: Record<string, unknown>) => Promise<T>;
  } catch {
    return null;
  }
}

/** Describes a write operation to enqueue. */
export interface EnqueueInput {
  operationType: string;
  method?: string;
  url: string;
  payload?: unknown;
}

/**
 * Enqueue a write operation for later replay (Req 4.1).
 * Returns the created operation, or null when not running on the desktop.
 */
export async function enqueueOperation(input: EnqueueInput): Promise<OfflineOperation | null> {
  const invoke = await getInvoke();
  if (!invoke) return null;
  const payload =
    input.payload === undefined
      ? ''
      : typeof input.payload === 'string'
        ? input.payload
        : JSON.stringify(input.payload);
  return invoke<OfflineOperation>('queue_operation', {
    operationType: input.operationType,
    method: input.method ?? 'POST',
    url: input.url,
    payload,
  });
}

/** List pending + failed operations for the management UI (Req 4.6). */
export async function getQueuedOperations(): Promise<OfflineOperation[]> {
  const invoke = await getInvoke();
  if (!invoke) return [];
  return invoke<OfflineOperation[]>('get_queued_operations');
}

/** List pending operations in FIFO order (Req 4.2). */
export async function getPendingOperations(): Promise<OfflineOperation[]> {
  const invoke = await getInvoke();
  if (!invoke) return [];
  return invoke<OfflineOperation[]>('get_pending_operations');
}

/** Pending operation count for the header badge (Req 4.5). */
export async function getQueueCount(): Promise<number> {
  const invoke = await getInvoke();
  if (!invoke) return 0;
  return invoke<number>('get_queue_count');
}

/** Cancel a queued operation before replay (Req 4.6). */
export async function cancelOperation(id: number): Promise<void> {
  const invoke = await getInvoke();
  if (!invoke) return;
  await invoke('cancel_operation', { id });
}

/** Reorder the queue from an explicit id ordering (Req 4.6). */
export async function reorderQueue(orderedIds: number[]): Promise<void> {
  const invoke = await getInvoke();
  if (!invoke) return;
  await invoke('reorder_queue', { orderedIds });
}

/** Record a replay outcome: remove on success, mark failed on failure (Req 4.3/4.4). */
export async function markOperationResult(
  id: number,
  success: boolean,
  error?: string | null,
): Promise<void> {
  const invoke = await getInvoke();
  if (!invoke) return;
  await invoke('mark_operation_result', { id, success, error: error ?? null });
}

/** Returns `true` when the configured API backend is reachable (Req 1.5). */
export async function checkConnectivity(): Promise<boolean> {
  const invoke = await getInvoke();
  // On the web there is no native probe; assume online (the UI relies on
  // navigator.onLine there instead).
  if (!invoke) return true;
  try {
    return await invoke<boolean>('check_connectivity');
  } catch {
    return false;
  }
}

/** Outcome of replaying a single queued operation. */
export interface ReplayOutcome {
  operation: OfflineOperation;
  success: boolean;
  error?: string;
}

/** Aggregate result of a replay pass. */
export interface ReplaySummary {
  succeeded: number;
  failed: number;
  outcomes: ReplayOutcome[];
}

/**
 * Replay a set of pending operations in FIFO order (Req 4.2).
 *
 * Pure with respect to I/O: the caller supplies `send` (which performs the real
 * API call) and `mark` (which records the outcome). On success the operation is
 * removed; on failure it is marked failed and processing continues with the
 * next operation (Req 4.3 / 4.4). Extracted for unit testing without Tauri.
 */
export async function replayOperations(
  pending: OfflineOperation[],
  send: (op: OfflineOperation) => Promise<void>,
  mark: (id: number, success: boolean, error?: string | null) => Promise<void>,
): Promise<ReplaySummary> {
  const outcomes: ReplayOutcome[] = [];
  let succeeded = 0;
  let failed = 0;

  for (const operation of pending) {
    try {
      await send(operation);
      await mark(operation.id, true);
      succeeded += 1;
      outcomes.push({ operation, success: true });
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      await mark(operation.id, false, message);
      failed += 1;
      outcomes.push({ operation, success: false, error: message });
    }
  }

  return { succeeded, failed, outcomes };
}

/** Default `send`: replay an operation via the authenticated API client. */
export async function sendOperation(op: OfflineOperation): Promise<void> {
  await fetchApi(op.url, {
    method: op.method,
    body: op.payload && op.payload.length > 0 ? op.payload : undefined,
  });
}

/**
 * Replay all pending operations against the live API (Req 4.2-4.4).
 * No-op returning an empty summary on the web.
 */
export async function replayQueue(): Promise<ReplaySummary> {
  const pending = await getPendingOperations();
  if (pending.length === 0) return { succeeded: 0, failed: 0, outcomes: [] };
  return replayOperations(pending, sendOperation, markOperationResult);
}

/** Format the pending-count badge text (null hides the badge). */
export function formatQueueBadge(count: number): string | null {
  if (count <= 0) return null;
  if (count > 99) return '99+';
  return String(count);
}
