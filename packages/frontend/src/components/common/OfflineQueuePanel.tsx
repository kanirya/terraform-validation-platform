import React, { useMemo } from 'react';
import Modal from './Modal';
import type { OfflineOperation } from '../../api/offlineQueue';
import styles from './OfflineQueuePanel.module.css';

/**
 * Management UI for the desktop offline queue (Requirement 4.6): view queued
 * operations, reorder them (move up / down), and cancel individual operations
 * before they are replayed.
 */

export interface OfflineQueuePanelProps {
  open: boolean;
  onClose: () => void;
  operations: OfflineOperation[];
  onCancel: (id: number) => void;
  onReorder: (orderedIds: number[]) => void;
  onReplayNow: () => void;
  isOnline: boolean;
  replaying: boolean;
}

function move<T>(list: T[], from: number, to: number): T[] {
  if (to < 0 || to >= list.length) return list;
  const next = [...list];
  const [item] = next.splice(from, 1);
  next.splice(to, 0, item);
  return next;
}

const OfflineQueuePanel: React.FC<OfflineQueuePanelProps> = ({
  open,
  onClose,
  operations,
  onCancel,
  onReorder,
  onReplayNow,
  isOnline,
  replaying,
}) => {
  // Reordering only applies to pending operations; failed entries stay put.
  const pending = useMemo(
    () => operations.filter((op) => op.status === 'pending'),
    [operations],
  );
  const failed = useMemo(
    () => operations.filter((op) => op.status === 'failed'),
    [operations],
  );

  const handleMove = (index: number, direction: -1 | 1) => {
    const reordered = move(pending, index, index + direction);
    if (reordered !== pending) {
      onReorder(reordered.map((op) => op.id));
    }
  };

  return (
    <Modal open={open} onClose={onClose} title="Offline queue">
      <div className={styles.statusRow}>
        <span className={isOnline ? styles.online : styles.offline}>
          {isOnline ? '● Online' : '● Offline'}
        </span>
        <button
          className={styles.replayBtn}
          onClick={onReplayNow}
          disabled={!isOnline || replaying || pending.length === 0}
        >
          {replaying ? 'Syncing…' : 'Sync now'}
        </button>
      </div>

      {operations.length === 0 ? (
        <p className={styles.empty}>No queued operations.</p>
      ) : (
        <>
          {pending.length > 0 && (
            <section className={styles.section}>
              <h3 className={styles.sectionTitle}>Pending ({pending.length})</h3>
              <ul className={styles.list}>
                {pending.map((op, index) => (
                  <li key={op.id} className={styles.item}>
                    <div className={styles.itemMain}>
                      <span className={styles.opType}>{op.operation_type}</span>
                      <span className={styles.opMeta}>
                        {op.method} {op.url}
                      </span>
                    </div>
                    <div className={styles.actions}>
                      <button
                        className={styles.iconBtn}
                        onClick={() => handleMove(index, -1)}
                        disabled={index === 0}
                        aria-label={`Move ${op.operation_type} up`}
                      >
                        ↑
                      </button>
                      <button
                        className={styles.iconBtn}
                        onClick={() => handleMove(index, 1)}
                        disabled={index === pending.length - 1}
                        aria-label={`Move ${op.operation_type} down`}
                      >
                        ↓
                      </button>
                      <button
                        className={styles.cancelBtn}
                        onClick={() => onCancel(op.id)}
                        aria-label={`Cancel ${op.operation_type}`}
                      >
                        Cancel
                      </button>
                    </div>
                  </li>
                ))}
              </ul>
            </section>
          )}

          {failed.length > 0 && (
            <section className={styles.section}>
              <h3 className={styles.sectionTitle}>Failed ({failed.length})</h3>
              <ul className={styles.list}>
                {failed.map((op) => (
                  <li key={op.id} className={`${styles.item} ${styles.failed}`}>
                    <div className={styles.itemMain}>
                      <span className={styles.opType}>{op.operation_type}</span>
                      <span className={styles.opError}>{op.error ?? 'Replay failed'}</span>
                    </div>
                    <div className={styles.actions}>
                      <button
                        className={styles.cancelBtn}
                        onClick={() => onCancel(op.id)}
                        aria-label={`Dismiss failed ${op.operation_type}`}
                      >
                        Dismiss
                      </button>
                    </div>
                  </li>
                ))}
              </ul>
            </section>
          )}
        </>
      )}
    </Modal>
  );
};

export default OfflineQueuePanel;
