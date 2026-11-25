import React, { useState, useEffect } from 'react';
import { getWebhookDeliveries, type WebhookDeliveryDto } from '../../api/client';
import Modal from '../common/Modal';
import styles from './DeliveryLogModal.module.css';

interface DeliveryLogModalProps {
  webhookId: string;
  onClose: () => void;
}

const PAGE_SIZE = 10;

const DeliveryLogModal: React.FC<DeliveryLogModalProps> = ({ webhookId, onClose }) => {
  const [deliveries, setDeliveries] = useState<WebhookDeliveryDto[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [expandedId, setExpandedId] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    (async () => {
      setLoading(true);
      try {
        const result = await getWebhookDeliveries(webhookId, page, PAGE_SIZE);
        if (!cancelled) {
          setDeliveries(result.items);
          setTotalCount(result.totalCount);
        }
      } catch { /* ignore */ }
      if (!cancelled) setLoading(false);
    })();
    return () => { cancelled = true; };
  }, [webhookId, page]);

  const totalPages = Math.max(1, Math.ceil(totalCount / PAGE_SIZE));

  const statusClass = (status: string) => {
    if (status === 'delivered') return styles.statusDelivered;
    if (status === 'failed') return styles.statusFailed;
    return styles.statusPending;
  };

  return (
    <Modal open onClose={onClose} title="Delivery Log">
      <div className={styles.content}>
        {loading ? (
          <div className={styles.loading}>Loading...</div>
        ) : deliveries.length === 0 ? (
          <div className={styles.empty}>No deliveries recorded yet.</div>
        ) : (
          <div className={styles.scrollArea}>
            <table className={styles.table}>
              <thead>
                <tr>
                  <th>Event</th>
                  <th>Status</th>
                  <th>HTTP</th>
                  <th>Attempts</th>
                  <th>Time</th>
                  <th></th>
                </tr>
              </thead>
              <tbody>
                {deliveries.map((d) => (
                  <React.Fragment key={d.id}>
                    <tr>
                      <td>{d.eventType}</td>
                      <td><span className={statusClass(d.status)}>{d.status}</span></td>
                      <td>{d.httpStatus ?? '—'}</td>
                      <td>{d.attempt}</td>
                      <td>{new Date(d.createdAt).toLocaleString()}</td>
                      <td>
                        {d.requestPayload && (
                          <button
                            className={styles.expandBtn}
                            onClick={() => setExpandedId(expandedId === d.id ? null : d.id)}
                          >
                            {expandedId === d.id ? 'Hide' : 'Payload'}
                          </button>
                        )}
                      </td>
                    </tr>
                    {expandedId === d.id && d.requestPayload && (
                      <tr className={styles.payloadRow}>
                        <td colSpan={6}>
                          <pre className={styles.payload}>
                            {(() => {
                              try { return JSON.stringify(JSON.parse(d.requestPayload), null, 2); } catch { return d.requestPayload; }
                            })()}
                          </pre>
                        </td>
                      </tr>
                    )}
                  </React.Fragment>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {totalCount > PAGE_SIZE && (
          <div className={styles.pagination}>
            <button className={styles.pageBtn} disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>← Prev</button>
            <span className={styles.pageInfo}>Page {page} of {totalPages}</span>
            <button className={styles.pageBtn} disabled={page >= totalPages} onClick={() => setPage((p) => p + 1)}>Next →</button>
          </div>
        )}
      </div>
    </Modal>
  );
};

export default DeliveryLogModal;
