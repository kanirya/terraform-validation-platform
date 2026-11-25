import React, { useState, useEffect } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { getNotifications, markAsRead, markAllAsRead, type NotificationDto } from '../../api/client';
import styles from './NotificationDropdown.module.css';

interface NotificationDropdownProps {
  onClose: () => void;
  onUnreadCountChange: (count: number | ((prev: number) => number)) => void;
  refresh: () => void;
}

export function getNotificationUrl(notification: NotificationDto, orgSlug: string): string {
  const base = `/app/${orgSlug}`;
  if (notification.resourceType === 'run' && notification.workspaceId) {
    return `${base}/workspaces/${notification.workspaceId}/runs/${notification.resourceId}`;
  }
  if (notification.resourceType === 'workspace') {
    return `${base}/workspaces/${notification.resourceId}`;
  }
  return `${base}/dashboard`;
}

function timeAgo(dateStr: string): string {
  const diff = Date.now() - new Date(dateStr).getTime();
  const mins = Math.floor(diff / 60000);
  if (mins < 1) return 'just now';
  if (mins < 60) return `${mins}m ago`;
  const hours = Math.floor(mins / 60);
  if (hours < 24) return `${hours}h ago`;
  const days = Math.floor(hours / 24);
  return `${days}d ago`;
}

const NotificationDropdown: React.FC<NotificationDropdownProps> = ({ onClose, onUnreadCountChange, refresh }) => {
  const navigate = useNavigate();
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const [notifications, setNotifications] = useState<NotificationDto[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    let cancelled = false;
    (async () => {
      try {
        const data = await getNotifications(20);
        if (!cancelled) setNotifications(data);
      } catch {
        // ignore
      } finally {
        if (!cancelled) setLoading(false);
      }
    })();
    return () => { cancelled = true; };
  }, []);

  const handleClick = async (n: NotificationDto) => {
    if (!n.isRead) {
      try {
        await markAsRead(n.id);
        setNotifications((prev) => prev.map((x) => (x.id === n.id ? { ...x, isRead: true } : x)));
        onUnreadCountChange((prev: number) => Math.max(0, prev - 1));
      } catch {
        // ignore
      }
    }
    const url = getNotificationUrl(n, orgSlug || 'local');
    navigate(url);
    onClose();
  };

  const handleMarkAllRead = async () => {
    try {
      await markAllAsRead();
      setNotifications((prev) => prev.map((x) => ({ ...x, isRead: true })));
      onUnreadCountChange(0);
      refresh();
    } catch {
      // ignore
    }
  };

  const handlePrefsClick = () => {
    navigate(`/app/${orgSlug || 'local'}/settings`);
    onClose();
  };

  const hasUnread = notifications.some((n) => !n.isRead);

  return (
    <div className={styles.dropdown}>
      <div className={styles.header}>
        <span className={styles.headerTitle}>Notifications</span>
        {hasUnread && (
          <button className={styles.markAllBtn} onClick={handleMarkAllRead}>
            Mark all as read
          </button>
        )}
      </div>
      <div className={styles.list}>
        {loading ? (
          <div className={styles.empty}>Loading...</div>
        ) : notifications.length === 0 ? (
          <div className={styles.empty}>No notifications yet</div>
        ) : (
          notifications.map((n) => (
            <button
              key={n.id}
              className={`${styles.item} ${!n.isRead ? styles.unread : ''}`}
              onClick={() => handleClick(n)}
            >
              <span className={`${styles.dot} ${n.isRead ? styles.dotRead : ''}`} />
              <div className={styles.itemContent}>
                <p className={styles.itemTitle}>{n.title}</p>
                <p className={styles.itemMessage}>{n.message}</p>
                <span className={styles.itemTime}>{timeAgo(n.createdAt)}</span>
              </div>
            </button>
          ))
        )}
      </div>
      <div className={styles.footer}>
        <button className={styles.prefsLink} onClick={handlePrefsClick}>
          ⚙ Notification Preferences
        </button>
      </div>
    </div>
  );
};

export default NotificationDropdown;
