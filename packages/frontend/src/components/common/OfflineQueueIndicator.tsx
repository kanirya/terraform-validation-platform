import React, { useState } from 'react';
import { useOfflineQueue } from '../../hooks/useOfflineQueue';
import { formatQueueBadge } from '../../api/offlineQueue';
import OfflineQueuePanel from './OfflineQueuePanel';
import styles from './OfflineQueueIndicator.module.css';

/**
 * Header connectivity indicator + offline queue badge (Requirements 1.5, 4.5, 4.6).
 *
 * Renders only inside the desktop shell. Shows a connectivity dot (Req 1.5), a
 * pending-operation count badge (Req 4.5), and opens the management panel for
 * viewing / reordering / cancelling queued operations (Req 4.6).
 */
const OfflineQueueIndicator: React.FC = () => {
  const {
    desktop,
    isOnline,
    operations,
    pendingCount,
    replaying,
    cancel,
    reorder,
    replayNow,
  } = useOfflineQueue();
  const [open, setOpen] = useState(false);

  // Only meaningful in the Tauri desktop app.
  if (!desktop) return null;

  const badge = formatQueueBadge(pendingCount);
  const statusLabel = isOnline ? 'Online' : 'Offline';

  return (
    <div className={styles.wrapper}>
      <button
        className={styles.indicatorBtn}
        onClick={() => setOpen((prev) => !prev)}
        aria-label={`Connectivity: ${statusLabel}${pendingCount > 0 ? `, ${pendingCount} queued operations` : ''}`}
        title={
          isOnline
            ? 'Connected to backend'
            : 'Offline — write actions are queued and will sync when reconnected'
        }
      >
        <span
          className={`${styles.dot} ${isOnline ? styles.dotOnline : styles.dotOffline}`}
          aria-hidden="true"
        />
        <span className={styles.label}>{statusLabel}</span>
        {badge && <span className={styles.badge}>{badge}</span>}
      </button>

      <OfflineQueuePanel
        open={open}
        onClose={() => setOpen(false)}
        operations={operations}
        onCancel={cancel}
        onReorder={reorder}
        onReplayNow={replayNow}
        isOnline={isOnline}
        replaying={replaying}
      />
    </div>
  );
};

export default OfflineQueueIndicator;
