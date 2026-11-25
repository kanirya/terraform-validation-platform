import { useCallback, useEffect, useRef, useState } from 'react';
import { useToast } from './useToast';
import {
  cancelOperation,
  checkConnectivity,
  getQueuedOperations,
  isDesktop,
  replayQueue,
  reorderQueue,
  type OfflineOperation,
} from '../api/offlineQueue';

/**
 * Drives the desktop offline queue UX (Requirement 4 + Requirement 1.5).
 *
 * - Polls native connectivity to the API backend and exposes `isOnline` for the
 *   header status indicator (Req 1.5).
 * - Tracks queued operations and the pending count for the header badge (Req 4.5).
 * - On an offline → online transition, replays pending operations in FIFO order
 *   and surfaces per-operation success/failure toasts (Req 4.2-4.4).
 * - Exposes cancel/reorder actions for the management panel (Req 4.6).
 *
 * On the web (non-Tauri) the hook stays inert: `isOnline` follows
 * `navigator.onLine` and the queue is always empty.
 */

const CONNECTIVITY_POLL_MS = 15000;

export interface UseOfflineQueueResult {
  desktop: boolean;
  isOnline: boolean;
  operations: OfflineOperation[];
  pendingCount: number;
  replaying: boolean;
  refresh: () => Promise<void>;
  cancel: (id: number) => Promise<void>;
  reorder: (orderedIds: number[]) => Promise<void>;
  replayNow: () => Promise<void>;
}

export function useOfflineQueue(): UseOfflineQueueResult {
  const desktop = isDesktop();
  const { showToast } = useToast();

  const [isOnline, setIsOnline] = useState<boolean>(
    typeof navigator !== 'undefined' ? navigator.onLine : true,
  );
  const [operations, setOperations] = useState<OfflineOperation[]>([]);
  const [replaying, setReplaying] = useState(false);

  // Guards so overlapping timers/events never launch concurrent replays.
  const replayingRef = useRef(false);
  const wasOnlineRef = useRef(isOnline);

  const refresh = useCallback(async () => {
    if (!desktop) return;
    try {
      setOperations(await getQueuedOperations());
    } catch {
      /* transient read error — keep last known state */
    }
  }, [desktop]);

  const runReplay = useCallback(async () => {
    if (!desktop || replayingRef.current) return;
    replayingRef.current = true;
    setReplaying(true);
    try {
      const summary = await replayQueue();
      for (const outcome of summary.outcomes) {
        if (outcome.success) {
          // Req 4.3 — success notification.
          showToast({
            type: 'success',
            message: `Synced queued action: ${outcome.operation.operation_type}`,
          });
        } else {
          // Req 4.4 — failure notification with details.
          showToast({
            type: 'error',
            message: `Failed to sync ${outcome.operation.operation_type}: ${outcome.error ?? 'unknown error'}`,
          });
        }
      }
      await refresh();
    } finally {
      replayingRef.current = false;
      setReplaying(false);
    }
  }, [desktop, refresh, showToast]);

  const replayNow = useCallback(async () => {
    await runReplay();
  }, [runReplay]);

  // React to a connectivity change: refresh the queue and, on restore, replay.
  const applyConnectivity = useCallback(
    (online: boolean) => {
      setIsOnline(online);
      const restored = online && !wasOnlineRef.current;
      wasOnlineRef.current = online;
      if (restored) {
        // Req 4.2 — connectivity restored triggers FIFO replay.
        void runReplay();
      }
    },
    [runReplay],
  );

  // Poll native connectivity on the desktop; fall back to browser events on web.
  useEffect(() => {
    if (!desktop) {
      const handleOnline = () => applyConnectivity(true);
      const handleOffline = () => applyConnectivity(false);
      window.addEventListener('online', handleOnline);
      window.addEventListener('offline', handleOffline);
      applyConnectivity(navigator.onLine);
      return () => {
        window.removeEventListener('online', handleOnline);
        window.removeEventListener('offline', handleOffline);
      };
    }

    let cancelled = false;
    const poll = async () => {
      const online = await checkConnectivity();
      if (!cancelled) applyConnectivity(online);
    };
    void poll();
    void refresh();
    const timer = setInterval(poll, CONNECTIVITY_POLL_MS);
    return () => {
      cancelled = true;
      clearInterval(timer);
    };
  }, [desktop, applyConnectivity, refresh]);

  const cancel = useCallback(
    async (id: number) => {
      await cancelOperation(id);
      await refresh();
    },
    [refresh],
  );

  const reorder = useCallback(
    async (orderedIds: number[]) => {
      await reorderQueue(orderedIds);
      await refresh();
    },
    [refresh],
  );

  const pendingCount = operations.filter((op) => op.status === 'pending').length;

  return {
    desktop,
    isOnline,
    operations,
    pendingCount,
    replaying,
    refresh,
    cancel,
    reorder,
    replayNow,
  };
}
