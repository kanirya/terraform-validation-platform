import { useState, useEffect } from 'react';
import { Link } from 'react-router-dom';
import {
  getAuditExportDestinations,
  createAuditExportDestination,
  deleteAuditExportDestination,
  testAuditExportDestination,
  getRetentionPolicy,
  updateRetentionPolicy,
  type ExportDestinationDto,
  type ExportDestinationType,
  type ExportDestinationConfigInput,
} from '../api/audit';
import styles from './AuditExportPage.module.css';

const RETENTION_OPTIONS: { label: string; value: number | null }[] = [
  { label: '30 days', value: 30 },
  { label: '60 days', value: 60 },
  { label: '90 days', value: 90 },
  { label: '180 days', value: 180 },
  { label: '365 days', value: 365 },
  { label: 'Indefinite', value: null },
];

const TYPE_LABELS: Record<ExportDestinationType, string> = {
  s3: 'AWS S3',
  cloudwatch: 'AWS CloudWatch Logs',
  siem: 'SIEM Webhook',
};

/** Extracts a human-readable message from a thrown fetchApi error (which wraps a JSON body). */
function errorMessage(err: unknown): string {
  const raw = err instanceof Error ? err.message : String(err);
  const jsonStart = raw.indexOf('{');
  if (jsonStart >= 0) {
    try {
      const parsed = JSON.parse(raw.slice(jsonStart));
      if (parsed && typeof parsed.error === 'string') return parsed.error;
    } catch {
      /* fall through to raw message */
    }
  }
  return raw;
}

type FormState = ExportDestinationConfigInput;

const emptyForm = (type: ExportDestinationType): FormState => ({
  destinationType: type,
  name: '',
  siemPayloadFormat: type === 'siem' ? 'json' : undefined,
});

/** One-line summary of a destination's key connection settings for the list view. */
function summarize(d: ExportDestinationDto): string {
  switch (d.destinationType) {
    case 's3':
      return [d.s3BucketName, d.s3Prefix, d.s3Region].filter(Boolean).join(' / ');
    case 'cloudwatch':
      return [d.cwLogGroupName, d.cwRegion].filter(Boolean).join(' / ');
    case 'siem':
      return [d.siemWebhookUrl, (d.siemPayloadFormat ?? '').toUpperCase()].filter(Boolean).join(' / ');
    default:
      return '';
  }
}

export default function AuditExportPage() {
  const [destinations, setDestinations] = useState<ExportDestinationDto[]>([]);
  const [retention, setRetention] = useState<number | null>(90);
  const [pendingRetention, setPendingRetention] = useState<number | null>(90);
  const [confirmShorten, setConfirmShorten] = useState(false);

  const [form, setForm] = useState<FormState>(emptyForm('s3'));
  const [saving, setSaving] = useState(false);
  const [testing, setTesting] = useState(false);
  const [feedback, setFeedback] = useState<{ kind: 'success' | 'error' | 'info'; text: string } | null>(null);

  useEffect(() => {
    getAuditExportDestinations().then(setDestinations).catch(() => setDestinations([]));
    getRetentionPolicy()
      .then((r) => {
        setRetention(r.days);
        setPendingRetention(r.days);
      })
      .catch(() => {
        /* retention defaults to 90 until the policy loads */
      });
  }, []);

  const setField = (key: keyof FormState, val: string) =>
    setForm((f) => ({ ...f, [key]: val }));

  const changeType = (type: ExportDestinationType) => {
    setForm(emptyForm(type));
    setFeedback(null);
  };

  const handleTest = async () => {
    setTesting(true);
    setFeedback(null);
    try {
      const result = await testAuditExportDestination(form);
      setFeedback(
        result.success
          ? { kind: 'success', text: 'Connectivity confirmed. A test event was delivered successfully.' }
          : { kind: 'error', text: result.error ?? 'Connectivity test failed.' },
      );
    } catch (err) {
      setFeedback({ kind: 'error', text: errorMessage(err) });
    } finally {
      setTesting(false);
    }
  };

  // Requirement 22.6/22.7 — the backend runs the connectivity probe on save and rejects the
  // request (HTTP 400) when the destination is unreachable, so a successful create implies a
  // confirmed connection. We surface the specific failure detail and keep the form intact so the
  // admin can correct it.
  const handleSave = async () => {
    setSaving(true);
    setFeedback(null);
    try {
      const created = await createAuditExportDestination(form);
      setDestinations((prev) => [...prev, created]);
      setForm(emptyForm(form.destinationType));
      setFeedback({ kind: 'success', text: 'Destination saved and connectivity confirmed.' });
    } catch (err) {
      setFeedback({ kind: 'error', text: errorMessage(err) });
    } finally {
      setSaving(false);
    }
  };

  const removeDest = async (id: string) => {
    try {
      await deleteAuditExportDestination(id);
      setDestinations((prev) => prev.filter((d) => d.id !== id));
    } catch (err) {
      setFeedback({ kind: 'error', text: errorMessage(err) });
    }
  };

  const commitRetention = (days: number | null) => {
    updateRetentionPolicy(days)
      .then((r) => {
        setRetention(r.days);
        setPendingRetention(r.days);
      })
      .catch((err) => setFeedback({ kind: 'error', text: errorMessage(err) }));
  };

  const handleRetentionChange = (val: string) => {
    const days = val === 'null' ? null : Number(val);
    setPendingRetention(days);
    // Requirement 24.5 — shortening the retention window permanently deletes older entries, so
    // require an explicit confirmation before applying. Moving to a longer period or "indefinite"
    // is non-destructive and applies immediately.
    const isShortening = retention !== null && (days === null ? false : days < retention);
    if (isShortening) setConfirmShorten(true);
    else commitRetention(days);
  };

  const confirmRetention = () => {
    commitRetention(pendingRetention);
    setConfirmShorten(false);
  };

  const cancelRetention = () => {
    setConfirmShorten(false);
    setPendingRetention(retention);
  };

  return (
    <div className={styles.container}>
      <div className={styles.header}>
        <h1>Audit Export</h1>
        <Link to="../audit" className={styles.backLink}>← Audit trail</Link>
      </div>
      <p className={styles.subtitle}>
        Configure where audit events are exported for long-term retention and SIEM integration, and
        set how long entries are kept in the platform.
      </p>

      <section className={styles.section}>
        <h2>Export Destinations</h2>
        {destinations.length === 0 ? (
          <p className={styles.empty}>No export destinations configured.</p>
        ) : (
          <div className={styles.existing}>
            {destinations.map((d) => (
              <div key={d.id} className={styles.destCard}>
                <strong>{TYPE_LABELS[d.destinationType] ?? d.destinationType}</strong>
                <span className={styles.destName}>{d.name}</span>
                <span className={styles.meta}>{summarize(d)}</span>
                <button className={styles.delBtn} onClick={() => removeDest(d.id)}>Remove</button>
              </div>
            ))}
          </div>
        )}

        <h3>Add Destination</h3>
        <div className={styles.fields}>
          <label className={styles.label}>
            <span>Type</span>
            <select
              className={styles.select}
              value={form.destinationType}
              onChange={(e) => changeType(e.target.value as ExportDestinationType)}
            >
              <option value="s3">AWS S3</option>
              <option value="cloudwatch">AWS CloudWatch Logs</option>
              <option value="siem">SIEM Webhook</option>
            </select>
          </label>

          <input
            className={styles.input}
            placeholder="Display name"
            value={form.name ?? ''}
            onChange={(e) => setField('name', e.target.value)}
          />

          {form.destinationType === 's3' && (
            <>
              <input className={styles.input} placeholder="Bucket name" value={form.s3BucketName ?? ''} onChange={(e) => setField('s3BucketName', e.target.value)} />
              <input className={styles.input} placeholder="Prefix (e.g. audit)" value={form.s3Prefix ?? ''} onChange={(e) => setField('s3Prefix', e.target.value)} />
              <input className={styles.input} placeholder="Region (e.g. us-east-1)" value={form.s3Region ?? ''} onChange={(e) => setField('s3Region', e.target.value)} />
              <input className={styles.input} placeholder="IAM role ARN (cross-account)" value={form.s3RoleArn ?? ''} onChange={(e) => setField('s3RoleArn', e.target.value)} />
            </>
          )}

          {form.destinationType === 'cloudwatch' && (
            <>
              <input className={styles.input} placeholder="Log group name" value={form.cwLogGroupName ?? ''} onChange={(e) => setField('cwLogGroupName', e.target.value)} />
              <input className={styles.input} placeholder="Region (e.g. us-east-1)" value={form.cwRegion ?? ''} onChange={(e) => setField('cwRegion', e.target.value)} />
              <input className={styles.input} placeholder="IAM role ARN (cross-account)" value={form.cwRoleArn ?? ''} onChange={(e) => setField('cwRoleArn', e.target.value)} />
            </>
          )}

          {form.destinationType === 'siem' && (
            <>
              <input className={styles.input} placeholder="Webhook URL (HTTPS)" value={form.siemWebhookUrl ?? ''} onChange={(e) => setField('siemWebhookUrl', e.target.value)} />
              <input className={styles.input} placeholder="Authentication header (e.g. Bearer …)" value={form.siemAuthHeader ?? ''} onChange={(e) => setField('siemAuthHeader', e.target.value)} />
              <label className={styles.label}>
                <span>Payload format</span>
                <select
                  className={styles.select}
                  value={form.siemPayloadFormat ?? 'json'}
                  onChange={(e) => setField('siemPayloadFormat', e.target.value)}
                >
                  <option value="json">JSON</option>
                  <option value="cef">CEF</option>
                </select>
              </label>
            </>
          )}
        </div>

        {feedback && (
          <div
            className={
              feedback.kind === 'success' ? styles.feedbackOk : feedback.kind === 'error' ? styles.feedbackErr : styles.feedbackInfo
            }
            role="status"
          >
            {feedback.text}
          </div>
        )}

        <div className={styles.actions}>
          <button className={styles.testBtn} onClick={handleTest} disabled={testing || saving}>
            {testing ? 'Testing…' : 'Test connectivity'}
          </button>
          <button className={styles.addBtn} onClick={handleSave} disabled={saving || testing}>
            {saving ? 'Saving…' : 'Save destination'}
          </button>
        </div>
      </section>

      <section className={styles.section}>
        <h2>Retention Policy</h2>
        <p className={styles.hint}>
          Controls how long audit entries are kept in the platform database. This does not affect
          data already delivered to external destinations.
        </p>
        <label className={styles.label}>
          <span>Retention period</span>
          <select
            className={styles.select}
            value={String(pendingRetention)}
            onChange={(e) => handleRetentionChange(e.target.value)}
          >
            {RETENTION_OPTIONS.map((o) => (
              <option key={String(o.value)} value={String(o.value)}>{o.label}</option>
            ))}
          </select>
        </label>

        {confirmShorten && (
          <div className={styles.confirm}>
            <p>
              Shortening the retention period will permanently delete audit entries older than the
              new window. This cannot be undone. Continue?
            </p>
            <button onClick={confirmRetention}>Confirm &amp; delete older entries</button>
            <button className={styles.cancelBtn} onClick={cancelRetention}>Cancel</button>
          </div>
        )}
      </section>
    </div>
  );
}
