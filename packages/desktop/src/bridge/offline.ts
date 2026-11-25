import { invoke } from "@tauri-apps/api/core";

/**
 * TypeScript bridge wrappers for the SQLite-backed offline operation queue.
 *
 * These delegate to the Rust Tauri commands in `src-tauri/src/offline_queue.rs`.
 * While the desktop app is offline, write operations are persisted locally
 * (Req 4.1) and replayed in FIFO order when connectivity returns (Req 4.2),
 * removing succeeded operations (Req 4.3) and marking failures without blocking
 * the rest (Req 4.4). The queue can be viewed, reordered, and cancelled before
 * replay (Req 4.6) and exposes a pending count for the header badge (Req 4.5).
 */

/** A single queued write operation, mirrors the Rust `QueuedOperation`. */
export interface OfflineOperation {
  id: number;
  /** Operation category, e.g. "run.trigger", "variable.update". */
  operation_type: string;
  /** HTTP method used when replaying. */
  method: string;
  /** API path (relative to the configured backend URL) to replay against. */
  url: string;
  /** JSON request body captured at enqueue time (empty string when none). */
  payload: string;
  /** "pending" | "failed" | "cancelled". */
  status: string;
  /** Failure detail from the last failed replay attempt, if any. */
  error: string | null;
  /** FIFO ordering key; lower positions replay first. */
  position: number;
  created_at: string;
}

/** Input describing a write operation to enqueue. */
export interface EnqueueInput {
  operationType: string;
  method?: string;
  url?: string;
  payload?: string;
}

/** Enqueue a write operation for later replay (Req 4.1). */
export async function enqueueOfflineOperation(op: EnqueueInput): Promise<OfflineOperation> {
  return invoke("queue_operation", {
    operationType: op.operationType,
    method: op.method ?? "POST",
    url: op.url ?? "",
    payload: op.payload ?? "",
  });
}

/** List pending + failed operations for the management UI (Req 4.6). */
export async function getQueuedOperations(): Promise<OfflineOperation[]> {
  return invoke("get_queued_operations");
}

/** List pending operations in FIFO replay order (Req 4.2). */
export async function getPendingOperations(): Promise<OfflineOperation[]> {
  return invoke("get_pending_operations");
}

/** Number of pending operations, for the header badge (Req 4.5). */
export async function getQueueCount(): Promise<number> {
  return invoke("get_queue_count");
}

/** Cancel a queued operation before replay (Req 4.6). */
export async function cancelQueuedOperation(id: number): Promise<void> {
  await invoke("cancel_operation", { id });
}

/** Reorder the queue from an explicit id ordering (Req 4.6). */
export async function reorderQueue(orderedIds: number[]): Promise<void> {
  await invoke("reorder_queue", { orderedIds });
}

/** Record a replay outcome: remove on success, mark failed on failure (Req 4.3/4.4). */
export async function markOperationResult(
  id: number,
  success: boolean,
  error?: string | null,
): Promise<void> {
  await invoke("mark_operation_result", { id, success, error: error ?? null });
}

/** Outcome of replaying a single queued operation. */
export interface ReplayOutcome {
  operation: OfflineOperation;
  success: boolean;
  error?: string;
}

/** Aggregate summary returned by {@link replayQueue}. */
export interface ReplaySummary {
  succeeded: number;
  failed: number;
  outcomes: ReplayOutcome[];
}

/**
 * Replay the queue in FIFO order (Req 4.2).
 *
 * `send` performs the actual authenticated API call for one operation. For each
 * pending operation we invoke `send`; on success the operation is removed and on
 * failure it is marked failed with the error detail — either way processing
 * continues with the next operation (Req 4.3 / 4.4). Callers surface per-operation
 * success/failure notifications via the returned outcomes.
 */
export async function replayQueue(
  send: (op: OfflineOperation) => Promise<void>,
): Promise<ReplaySummary> {
  const pending = await getPendingOperations();
  const outcomes: ReplayOutcome[] = [];
  let succeeded = 0;
  let failed = 0;

  for (const operation of pending) {
    try {
      await send(operation);
      await markOperationResult(operation.id, true);
      succeeded += 1;
      outcomes.push({ operation, success: true });
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      await markOperationResult(operation.id, false, message);
      failed += 1;
      outcomes.push({ operation, success: false, error: message });
      // Continue with the remaining operations (Req 4.4).
    }
  }

  return { succeeded, failed, outcomes };
}
