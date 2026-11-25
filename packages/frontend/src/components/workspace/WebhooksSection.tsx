import React, { useState, useEffect } from 'react';
import {
  listWebhooks, registerWebhook, updateWebhook, deleteWebhook,
  type WebhookDto,
} from '../../api/client';
import { useOrgRole } from '../../hooks/useOrgRole';
import Button from '../common/Button';
import Modal from '../common/Modal';
import DeliveryLogModal from './DeliveryLogModal';
import styles from './WebhooksSection.module.css';

const ALL_EVENT_TYPES = [
  'run:started', 'run:completed', 'run:failed',
  'apply:started', 'apply:completed', 'apply:failed',
  'workspace:created', 'workspace:deleted',
];

const WebhooksSection: React.FC = () => {
  const { isOperator } = useOrgRole();
  const [webhooks, setWebhooks] = useState<WebhookDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [showForm, setShowForm] = useState(false);
  const [editId, setEditId] = useState<string | null>(null);
  const [deliveryWebhookId, setDeliveryWebhookId] = useState<string | null>(null);

  // Form state
  const [formUrl, setFormUrl] = useState('');
  const [formSecret, setFormSecret] = useState('');
  const [formEvents, setFormEvents] = useState<string[]>([]);
  const [formScope, setFormScope] = useState<'workspace' | 'organization'>('organization');
  const [formActive, setFormActive] = useState(true);
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);

  if (!isOperator) return null;

  const fetchWebhooks = async () => {
    setLoading(true);
    try {
      setWebhooks(await listWebhooks('organization'));
    } catch { /* ignore */ }
    setLoading(false);
  };

  useEffect(() => { fetchWebhooks(); }, []);

  const resetForm = () => {
    setFormUrl(''); setFormSecret(''); setFormEvents([]); setFormScope('organization');
    setFormActive(true); setFormError(null); setEditId(null); setShowForm(false);
  };

  const openEdit = (w: WebhookDto) => {
    setEditId(w.id);
    setFormUrl(w.url);
    setFormSecret('');
    setFormEvents(w.events);
    setFormScope(w.scope as 'workspace' | 'organization');
    setFormActive(w.active);
    setShowForm(true);
  };

  const toggleEvent = (evt: string) => {
    setFormEvents((prev) =>
      prev.includes(evt) ? prev.filter((e) => e !== evt) : [...prev, evt]
    );
  };

  const handleSave = async () => {
    if (!formUrl.trim()) { setFormError('URL is required'); return; }
    if (formEvents.length === 0) { setFormError('Select at least one event type'); return; }
    if (!editId && !formSecret.trim()) { setFormError('Secret is required'); return; }

    setSaving(true); setFormError(null);
    try {
      if (editId) {
        await updateWebhook(editId, {
          url: formUrl,
          ...(formSecret ? { secret: formSecret } : {}),
          events: formEvents,
          active: formActive,
        });
      } else {
        await registerWebhook({
          url: formUrl,
          secret: formSecret,
          events: formEvents,
          scope: formScope,
        });
      }
      resetForm();
      await fetchWebhooks();
    } catch (err: any) {
      setFormError(err?.message ?? 'Failed to save webhook');
    }
    setSaving(false);
  };

  const handleDelete = async (id: string) => {
    if (!confirm('Delete this webhook?')) return;
    try { await deleteWebhook(id); await fetchWebhooks(); } catch { /* ignore */ }
  };

  return (
    <div className={styles.section}>
      <div className={styles.sectionHeader}>
        <h2 className={styles.sectionTitle}>Webhooks</h2>
        <p className={styles.sectionDesc}>Configure outbound webhooks to notify external systems of run and workspace events.</p>
        <Button variant="primary" size="sm" onClick={() => setShowForm(true)}>+ Add Webhook</Button>
      </div>

      {loading ? (
        <div className={styles.loading}>Loading...</div>
      ) : webhooks.length === 0 ? (
        <div className={styles.empty}>
          <p>No webhooks configured. Add one to send event notifications to external systems.</p>
        </div>
      ) : (
        <div className={styles.webhookList}>
          {webhooks.map((w) => (
            <div key={w.id} className={styles.webhookCard}>
              <div className={styles.webhookInfo}>
                <div className={styles.webhookUrl}>{w.url}</div>
                <div className={styles.webhookMeta}>
                  <span>
                    <span className={`${styles.statusDot} ${w.active ? styles.statusActive : styles.statusInactive}`} />{' '}
                    {w.active ? 'Active' : 'Inactive'}
                  </span>
                  <span>{w.events.map((e) => <span key={e} className={styles.eventTag}>{e}</span>)}</span>
                  <span>{new Date(w.createdAt).toLocaleDateString()}</span>
                </div>
              </div>
              <div className={styles.webhookActions}>
                <button className={styles.actionBtn} onClick={() => setDeliveryWebhookId(w.id)} title="View deliveries">📋 Deliveries</button>
                <button className={styles.actionBtn} onClick={() => openEdit(w)} title="Edit">✏️ Edit</button>
                <button className={`${styles.actionBtn} ${styles.deleteBtn}`} onClick={() => handleDelete(w.id)} title="Delete">🗑 Delete</button>
              </div>
            </div>
          ))}
        </div>
      )}

      {/* Add/Edit Modal */}
      <Modal open={showForm} onClose={resetForm} title={editId ? 'Edit Webhook' : 'Add Webhook'}>
        <div className={styles.form}>
          <div className={styles.formGroup}>
            <label>Payload URL</label>
            <input className={styles.input} value={formUrl} onChange={(e) => setFormUrl(e.target.value)} placeholder="https://example.com/webhook" />
          </div>
          <div className={styles.formGroup}>
            <label>Secret</label>
            <input className={styles.input} type="password" value={formSecret} onChange={(e) => setFormSecret(e.target.value)} placeholder={editId ? 'Enter new secret to update' : 'Webhook signing secret'} autoComplete="off" />
          </div>
          <div className={styles.formGroup}>
            <label>Event Types</label>
            <div className={styles.checkboxGroup}>
              {ALL_EVENT_TYPES.map((evt) => (
                <label key={evt} className={styles.checkboxLabel}>
                  <input type="checkbox" checked={formEvents.includes(evt)} onChange={() => toggleEvent(evt)} />
                  {evt}
                </label>
              ))}
            </div>
          </div>
          {!editId && (
            <div className={styles.formGroup}>
              <label>Scope</label>
              <select className={styles.select} value={formScope} onChange={(e) => setFormScope(e.target.value as any)}>
                <option value="organization">Organization</option>
                <option value="workspace">Workspace</option>
              </select>
            </div>
          )}
          {editId && (
            <div className={styles.formGroup}>
              <label>Active</label>
              <div className={styles.toggleRow}>
                <input type="checkbox" checked={formActive} onChange={(e) => setFormActive(e.target.checked)} />
                <span style={{ fontSize: 'var(--font-size-sm)', color: 'var(--text-secondary)' }}>{formActive ? 'Enabled' : 'Disabled'}</span>
              </div>
            </div>
          )}
          {formError && <div className={styles.formError}>⚠ {formError}</div>}
          <div className={styles.formActions}>
            <Button variant="secondary" size="sm" onClick={resetForm}>Cancel</Button>
            <Button variant="primary" size="sm" onClick={handleSave} loading={saving}>{editId ? 'Update' : 'Add Webhook'}</Button>
          </div>
        </div>
      </Modal>

      {/* Delivery Log Modal */}
      {deliveryWebhookId && (
        <DeliveryLogModal webhookId={deliveryWebhookId} onClose={() => setDeliveryWebhookId(null)} />
      )}
    </div>
  );
};

export default WebhooksSection;
