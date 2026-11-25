import React, { useState, useRef, useEffect } from 'react';
import { useNotificationSSE } from '../../hooks/useNotificationSSE';
import NotificationDropdown from './NotificationDropdown';
import styles from './NotificationBell.module.css';

export function formatBadge(count: number): string | null {
  if (count <= 0) return null;
  if (count > 99) return '99+';
  return String(count);
}

const NotificationBell: React.FC = () => {
  const { unreadCount, setUnreadCount, refresh } = useNotificationSSE();
  const [open, setOpen] = useState(false);
  const wrapperRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const handler = (e: MouseEvent) => {
      if (wrapperRef.current && !wrapperRef.current.contains(e.target as Node)) {
        setOpen(false);
      }
    };
    document.addEventListener('mousedown', handler);
    return () => document.removeEventListener('mousedown', handler);
  }, [open]);

  const badgeText = formatBadge(unreadCount);

  return (
    <div className={styles.bellWrapper} ref={wrapperRef}>
      <button
        className={styles.bellBtn}
        onClick={() => setOpen((prev) => !prev)}
        aria-label={`Notifications${unreadCount > 0 ? `, ${unreadCount} unread` : ''}`}
      >
        🔔
        {badgeText && <span className={styles.badge}>{badgeText}</span>}
      </button>
      {open && (
        <NotificationDropdown
          onClose={() => setOpen(false)}
          onUnreadCountChange={setUnreadCount}
          refresh={refresh}
        />
      )}
    </div>
  );
};

export default NotificationBell;
