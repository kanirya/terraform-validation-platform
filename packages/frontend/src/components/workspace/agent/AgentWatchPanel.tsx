import React, { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  getAgentFindings,
  getAgentWatch,
  investigateAgentFinding,
  runAgentWatch,
  saveAgentWatch,
  type AgentFinding,
  type AgentStatus,
  type AgentWatchSettings,
} from '../../../api/agent';
import { relativeTime } from './agentTimeline';
import styles from './AgentWorkbench.module.css';

const cls = (...names: (string | false | null | undefined)[]) => names.filter(Boolean).join(' ');
const errorText = (e: unknown) => (e instanceof Error ? e.message.replace(/^API \d+: /, '') : String(e));

const KIND_LABEL: Record<string, string> = {
  drift: 'Drift',
  missing: 'Missing in AWS',
  unmanaged: 'Unmanaged',
  security: 'Security',
  cost: 'Cost',
  scan_error: 'Scan problem',
};

const SEVERITY_ORDER: Record<string, number> = { critical: 0, high: 1, medium: 2, low: 3, info: 4 };

interface AgentWatchPanelProps {
  workspaceId: string;
  status?: AgentStatus;
  onOpenSession: (sessionId: string) => void;
}

const AgentWatchPanel: React.FC<AgentWatchPanelProps> = ({ workspaceId, status, onOpenSession }) => {
  const qc = useQueryClient();
  const watch = useQuery({ queryKey: ['agent-watch', workspaceId], queryFn: () => getAgentWatch(workspaceId) });
  const findings = useQuery({ queryKey: ['agent-findings', workspaceId], queryFn: () => getAgentFindings(workspaceId), refetchInterval: 15_000 });
  const [form, setForm] = useState<AgentWatchSettings | null>(null);
  const [saving, setSaving] = useState(false);
  const [checking, setChecking] = useState(false);
  const [message, setMessage] = useState<{ text: string; error?: boolean } | null>(null);
  const [showResolved, setShowResolved] = useState(false);
  const [investigating, setInvestigating] = useState<string | null>(null);

  useEffect(() => {
    if (watch.data && !form) setForm(watch.data.settings);
  }, [watch.data, form]);

  const refresh = () => {
    qc.invalidateQueries({ queryKey: ['agent-findings', workspaceId] });
    qc.invalidateQueries({ queryKey: ['agent-watch', workspaceId] });
  };

  const save = async (next: AgentWatchSettings) => {
    setForm(next);
    setSaving(true);
    setMessage(null);
    try {
      const r = await saveAgentWatch(workspaceId, next);
      setForm(r.settings);
      setMessage({ text: next.enabled ? `Watching every ${r.settings.intervalMinutes} min.` : 'Watching is off.' });
      refresh();
    } catch (e) {
      setMessage({ text: errorText(e), error: true });
    } finally {
      setSaving(false);
    }
  };

  const checkNow = async () => {
    setChecking(true);
    setMessage(null);
    try {
      const r = await runAgentWatch(workspaceId);
      setMessage({ text: r.check.summary, error: r.check.status === 'error' });
      if (r.settings) setForm(r.settings);
      refresh();
    } catch (e) {
      setMessage({ text: errorText(e), error: true });
    } finally {
      setChecking(false);
    }
  };

  const investigate = async (f: AgentFinding) => {
    if (f.investigationSessionId) {
      onOpenSession(f.investigationSessionId);
      return;
    }
    setInvestigating(f.id);
    try {
      const session = await investigateAgentFinding(workspaceId, f.id, { mode: 'ask', target: form?.target });
      qc.invalidateQueries({ queryKey: ['agent-sessions', workspaceId] });
      onOpenSession(session.id);
    } catch (e) {
      setMessage({ text: errorText(e), error: true });
    } finally {
      setInvestigating(null);
    }
  };

  const all = findings.data?.findings.findings ?? [];
  const open = all.filter(f => !f.resolvedAt).sort((a, b) => (SEVERITY_ORDER[a.severity] ?? 9) - (SEVERITY_ORDER[b.severity] ?? 9));
  const resolved = all.filter(f => f.resolvedAt).sort((a, b) => (b.resolvedAt ?? '').localeCompare(a.resolvedAt ?? ''));
  const history = [...(findings.data?.findings.history ?? [])].reverse().slice(0, 6);
  const isChecking = checking || !!findings.data?.checking;

  return (
    <div className={styles.watch}>
      <div className={styles.watchSettings}>
        <div className={styles.cardTitle}>Watch live AWS</div>
        <div className={styles.cardText}>
          The watcher compares this workspace's state with the live account, audits security and optionally cost, and notifies you about new
          problems. It uses the workspace's own AWS credentials.
        </div>
        {form ? (
          <>
            <label className={styles.toggleRow}>
              <input type="checkbox" checked={form.enabled} disabled={saving} onChange={e => save({ ...form, enabled: e.target.checked })} />
              <span>Watch this workspace</span>
            </label>
            <div className={styles.fieldRow}>
              <span>Every</span>
              <select
                className={styles.select}
                value={form.intervalMinutes}
                disabled={saving}
                onChange={e => save({ ...form, intervalMinutes: Number(e.target.value) })}
              >
                {[5, 15, 30, 60, 180, 720, 1440].map(m => (
                  <option key={m} value={m}>
                    {m < 60 ? `${m} minutes` : m === 60 ? '1 hour' : m === 1440 ? '24 hours' : `${m / 60} hours`}
                  </option>
                ))}
              </select>
            </div>
            <div className={styles.fieldRow}>
              <span>Target</span>
              <div className={styles.segment}>
                <button className={cls(styles.segBtn, form.target === 'aws' && styles.segActiveAws)} disabled={saving} onClick={() => save({ ...form, target: 'aws' })}>
                  ☁️ AWS
                </button>
                <button
                  className={cls(styles.segBtn, form.target === 'localstack' && styles.segActive)}
                  disabled={saving || status?.localStackEnabled === false}
                  onClick={() => save({ ...form, target: 'localstack' })}
                >
                  🧪 LocalStack
                </button>
              </div>
            </div>
            <div className={styles.checks}>
              {(
                [
                  ['checkDrift', '🔄 Drift (state vs live)'],
                  ['checkSecurity', '🛡️ Security audit'],
                  ['checkCost', '💰 Cost scan'],
                  ['autoInvestigate', '🤖 Start an agent session for new serious findings'],
                ] as [keyof AgentWatchSettings, string][]
              ).map(([key, label]) => (
                <label key={key} className={styles.toggleRow}>
                  <input type="checkbox" checked={!!form[key]} disabled={saving} onChange={e => save({ ...form, [key]: e.target.checked })} />
                  <span>{label}</span>
                </label>
              ))}
            </div>
            <button className={styles.primaryBtn} onClick={checkNow} disabled={isChecking}>
              {isChecking ? (
                <>
                  <span className={styles.spinner} /> Checking AWS…
                </>
              ) : (
                '🔍 Check now'
              )}
            </button>
            {form.lastRunAt && (
              <div className={styles.cardText}>
                Last check {relativeTime(form.lastRunAt)}: <span className={cls(styles.statusChip, styles[`chip_${form.lastStatus}`])}>{form.lastStatus}</span>
              </div>
            )}
          </>
        ) : (
          <div className={styles.loading}>{watch.error ? errorText(watch.error) : 'Loading…'}</div>
        )}
        {message && <div className={message.error ? styles.errorBox : styles.infoBox}>{message.text}</div>}
        {history.length > 0 && (
          <div className={styles.history}>
            <div className={styles.label}>Recent checks</div>
            {history.map(h => (
              <div key={h.at} className={styles.historyRow} title={h.summary}>
                <span className={cls(styles.dot, styles[`dot_${h.status === 'success' ? 'idle' : h.status === 'error' ? 'failed' : 'waiting_approval'}`])} />
                <span>{relativeTime(h.at)}</span>
                <span className={styles.historyCounts}>
                  {h.open} open · +{h.new} · ✓{h.resolved}
                </span>
              </div>
            ))}
          </div>
        )}
      </div>

      <div className={styles.findings}>
        <div className={styles.findingsHead}>
          <div className={styles.cardTitle}>
            Findings <span className={styles.countPill}>{open.length} open</span>
          </div>
          {resolved.length > 0 && (
            <button className={styles.linkBtn} onClick={() => setShowResolved(s => !s)}>
              {showResolved ? 'Hide resolved' : `Show ${resolved.length} resolved`}
            </button>
          )}
        </div>
        {open.length === 0 && (
          <div className={styles.emptyFindings}>
            {findings.data?.findings.history.length ? '✅ No open findings. The live resources match the state and the checks found no issues.' : 'No checks yet. Press "Check now".'}
          </div>
        )}
        {open.map(f => (
          <FindingRow key={f.id} finding={f} busy={investigating === f.id} onInvestigate={() => investigate(f)} canInvestigate={!!status?.configured} />
        ))}
        {showResolved &&
          resolved.map(f => <FindingRow key={f.id} finding={f} busy={false} onInvestigate={() => investigate(f)} canInvestigate={!!f.investigationSessionId} />)}
      </div>
    </div>
  );
};

const FindingRow: React.FC<{ finding: AgentFinding; busy: boolean; canInvestigate: boolean; onInvestigate: () => void }> = ({
  finding: f,
  busy,
  canInvestigate,
  onInvestigate,
}) => (
  <div className={cls(styles.finding, f.resolvedAt && styles.findingResolved)}>
    <span className={cls(styles.severity, styles[`sev_${f.severity}`])}>{f.severity}</span>
    <div className={styles.findingBody}>
      <div className={styles.findingTop}>
        <span className={styles.kindTag}>{KIND_LABEL[f.kind] ?? f.kind}</span>
        <code className={styles.resource}>{f.resource}</code>
      </div>
      <div className={styles.findingTitle}>{f.title}</div>
      {f.detail && <div className={styles.findingDetail}>{f.detail}</div>}
      <div className={styles.findingMeta}>
        {f.changedBy && <span>🕵️ changed by {f.changedBy} · </span>}
        {f.resolvedAt ? `resolved ${relativeTime(f.resolvedAt)}` : `since ${relativeTime(f.firstSeen)}`}
      </div>
    </div>
    {f.kind !== 'scan_error' && canInvestigate && (
      <button className={styles.fixBtn} onClick={onInvestigate} disabled={busy}>
        {busy ? '…' : f.investigationSessionId ? 'Open session' : '🤖 Fix with agent'}
      </button>
    )}
  </div>
);

export default AgentWatchPanel;
