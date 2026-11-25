import { useEffect, useRef, useState, useCallback } from 'react';
import { getUnreadCount } from '../api/client';

const BASE_URL = (import.meta as any).env?.VITE_API_BASE_URL ?? 'http://localhost:5000';
const MAX_RETRIES = 3;
const POLL_INTERVAL = 30_000; // 30 seconds

export interface NotificationSSEEvent {
  id: string;
  eventType: string;
  title: string;
  message: string;
  resourceType: string;
  resourceId: string;
  workspaceId?: string;
  createdAt: string;
}

export function useNotificationSSE() {
  const [unreadCount, setUnreadCount] = useState(0);
  const [connected, setConnected] = useState(false);
  const [usingPolling, setUsingPolling] = useState(false);
  const [latestEvent, setLatestEvent] = useState<NotificationSSEEvent | null>(null);
  const pollTimerRef = useRef<ReturnType<typeof setInterval> | null>(null);
  const esRef = useRef<EventSource | null>(null);
  const closedRef = useRef(false);

  const fetchUnreadCount = useCallback(async () => {
    try {
      const count = await getUnreadCount();
      setUnreadCount(count);
    } catch {
      // ignore polling errors
    }
  }, []);

  const startPolling = useCallback(() => {
    if (pollTimerRef.current) return;
    setUsingPolling(true);
    fetchUnreadCount();
    pollTimerRef.current = setInterval(fetchUnreadCount, POLL_INTERVAL);
  }, [fetchUnreadCount]);

  const stopPolling = useCallback(() => {
    if (pollTimerRef.current) {
      clearInterval(pollTimerRef.current);
      pollTimerRef.current = null;
    }
    setUsingPolling(false);
  }, []);

  useEffect(() => {
    closedRef.current = false;
    let retries = 0;
    let retryTimer: ReturnType<typeof setTimeout> | null = null;

    function connect() {
      if (closedRef.current) return;

      const token = localStorage.getItem('auth_token');
      const url = token
        ? `${BASE_URL}/api/v1/notifications/stream?token=${encodeURIComponent(token)}`
        : `${BASE_URL}/api/v1/notifications/stream`;

      const es = new EventSource(url);
      esRef.current = es;

      es.onopen = () => {
        retries = 0;
        setConnected(true);
        stopPolling();
      };

      es.onmessage = (msg) => {
        try {
          const data = JSON.parse(msg.data);
          if (data.unreadCount !== undefined) {
            setUnreadCount(data.unreadCount);
          } else {
            // New notification event
            setLatestEvent(data as NotificationSSEEvent);
            setUnreadCount((prev) => prev + 1);
          }
        } catch {
          // ignore malformed events
        }
      };

      es.onerror = () => {
        es.close();
        esRef.current = null;
        setConnected(false);

        if (closedRef.current) return;

        if (retries < MAX_RETRIES) {
          const delay = Math.pow(2, retries) * 1000; // 1s, 2s, 4s
          retries++;
          retryTimer = setTimeout(connect, delay);
        } else {
          // Fall back to polling
          startPolling();
        }
      };
    }

    // Fetch initial unread count, then try SSE
    fetchUnreadCount();
    connect();

    return () => {
      closedRef.current = true;
      if (retryTimer) clearTimeout(retryTimer);
      esRef.current?.close();
      esRef.current = null;
      setConnected(false);
      stopPolling();
    };
  }, [fetchUnreadCount, startPolling, stopPolling]);

  const refresh = useCallback(() => {
    fetchUnreadCount();
  }, [fetchUnreadCount]);

  return { unreadCount, setUnreadCount, connected, usingPolling, latestEvent, refresh };
}
