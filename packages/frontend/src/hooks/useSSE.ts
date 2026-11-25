import { useEffect, useRef, useState } from 'react';
import type { RunStatusEvent } from '../api/client';

const BASE_URL = (import.meta as any).env?.VITE_API_BASE_URL ?? 'http://localhost:5000';
const MAX_RETRIES = 3;
const TERMINAL_STATUSES = ['Applied', 'Errored', 'Discarded', 'Cancelled'];

export function useSSE(
  runId: string | null,
  onEvent: (event: RunStatusEvent) => void,
): { connected: boolean; error: boolean } {
  const [connected, setConnected] = useState(false);
  const [error, setError] = useState(false);
  const onEventRef = useRef(onEvent);
  onEventRef.current = onEvent;

  useEffect(() => {
    if (!runId) return;

    let es: EventSource | null = null;
    let retries = 0;
    let retryTimer: ReturnType<typeof setTimeout> | null = null;
    let closed = false;

    function connect() {
      if (closed) return;

      es = new EventSource(`${BASE_URL}/api/v1/events/${runId}`);

      es.onopen = () => {
        retries = 0;
        setConnected(true);
        setError(false);
      };

      es.onmessage = (msg) => {
        try {
          const data = JSON.parse(msg.data) as RunStatusEvent;
          onEventRef.current(data);

          if (TERMINAL_STATUSES.includes(data.status)) {
            cleanup();
          }
        } catch {
          // ignore malformed events
        }
      };

      es.onerror = () => {
        es?.close();
        setConnected(false);

        if (closed) return;

        if (retries < MAX_RETRIES) {
          const delay = Math.pow(2, retries) * 1000; // 1s, 2s, 4s
          retries++;
          retryTimer = setTimeout(connect, delay);
        } else {
          setError(true);
        }
      };
    }

    function cleanup() {
      closed = true;
      if (retryTimer) clearTimeout(retryTimer);
      es?.close();
      setConnected(false);
    }

    connect();

    return cleanup;
  }, [runId]);

  return { connected, error };
}
