import React, { useEffect, useMemo, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  createAgentSession,
  deleteAgentSession,
  getAgentEvents,
  getAgentSession,
  getAgentStatus,
  listAgentSessions,
  resolveAgentApproval,
  revertAgentChange,
  sendAgentMessage,
  stopAgentSession,
  updateAgentSession,
  type AgentEvent,
  type AgentMode,
  type AgentSessionState,
  type AgentStatus,
  type AgentTarget,
} from '../../../api/agent';
import MarkdownMessage from '../MarkdownMessage';
import AgentPanel from '../AgentPanel';
import AgentWatchPanel from './AgentWatchPanel';
import {
  STARTER_PROMPTS,
  buildTimeline,
  diffLineKind,
  diffStats,
  mergeEvents,
  relativeTime,
  summarizeArgs,
  toolMeta,
  type TimelineItem,
} from './agentTimeline';
import styles from './AgentWorkbench.module.css';

interface AgentWorkbenchProps {
  workspaceId: string;
  workspaceName: string;
}

type View = 'agent' | 'watch' | 'classic';

const cls = (...names: (string | false | null | undefined)[]) => names.filter(Boolean).join(' ');

const errorText = (e: unknown) => (e instanceof Error ? e.message.replace(/^API \d+: /, '') : String(e));

const AgentWorkbench: React.FC<AgentWorkbenchProps> = ({ workspaceId, workspaceName }) => {
  const [view, setView] = useState<View>('agent');
  const [selected, setSelected] = useState<string | null>(null);
  const status = useQuery({ queryKey: ['agent-status', workspaceId], queryFn: () => getAgentStatus(workspaceId), staleTime: 60_000 });

  const openSession = (id: string) => {
    setSelected(id);
    setView('agent');
  };

  return (
    <div className={styles.workbench}>
      <div className={styles.topbar}>
        <div className={styles.brand}>
          <span className={styles.brandIcon}>🤖</span>
          <div>
            <div className={styles.brandTitle}>Infrastructure Agent</div>
            <div className={styles.brandSub}>{workspaceName}</div>
          </div>
        </div>
        <ModelBadge status={status.data} />
        <div className={styles.viewTabs} role="tablist">
          {([
            ['agent', '💬 Agent'],
            ['watch', '👁️ AWS Watcher'],
            ['classic', '⚡ Quick scans'],
          ] as [View, string][]).map(([id, label]) => (
            <button key={id} role="tab" aria-selected={view === id} className={cls(styles.viewTab, view === id && styles.viewTabActive)} onClick={() => setView(id)}>
              {label}
            </button>
          ))}
        </div>
      </div>

      {status.data && !status.data.configured && view !== 'classic' && (
        <div className={styles.banner}>
          <strong>No AI model configured.</strong> {status.data.hint}
        </div>
      )}

      {view === 'agent' && <AgentSessions workspaceId={workspaceId} selected={selected} onSelect={setSelected} status={status.data} />}
      {view === 'watch' && <AgentWatchPanel workspaceId={workspaceId} onOpenSession={openSession} status={status.data} />}
      {view === 'classic' && <AgentPanel workspaceId={workspaceId} workspaceName={workspaceName} />}
    </div>
  );
};

const ModelBadge: React.FC<{ status?: AgentStatus }> = ({ status }) => {
  if (!status) return <span className={styles.modelBadge}>…</span>;
  if (!status.configured) return <span className={cls(styles.modelBadge, styles.modelBadgeOff)}>model: not configured</span>;
  return (
    <span className={styles.modelBadge} title={`Configured through ${status.source}`}>
      <span className={styles.liveDot} /> {status.provider} · {status.model}
      {(status.source === 'company key' || status.source === 'personal key') && <> · {status.source}</>}
    </span>
  );
};

// ------------------------------------------------------------------------------------------------
// Sessions: list + selected session or new-session form
// ------------------------------------------------------------------------------------------------

const AgentSessions: React.FC<{ workspaceId: string; selected: string | null; onSelect: (id: string | null) => void; status?: AgentStatus }> = ({
  workspaceId,
  selected,
  onSelect,
  status,
}) => {
  const qc = useQueryClient();
  const sessions = useQuery({ queryKey: ['agent-sessions', workspaceId], queryFn: () => listAgentSessions(workspaceId), refetchInterval: 8000 });
  const refresh = () => qc.invalidateQueries({ queryKey: ['agent-sessions', workspaceId] });

  return (
    <div className={styles.body}>
      <aside className={styles.sidebar}>
        <button className={styles.newBtn} onClick={() => onSelect(null)}>
          + New session
        </button>
        <div className={styles.sessionList}>
          {(sessions.data ?? []).map(s => (
            <button key={s.id} className={cls(styles.sessionItem, s.id === selected && styles.sessionActive)} onClick={() => onSelect(s.id)}>
              <span className={styles.sessionTop}>
                <span className={cls(styles.dot, styles[`dot_${s.status}`])} />
                <span className={styles.sessionTitle}>
                  {s.source === 'watcher' ? '👁️ ' : ''}
                  {s.title}
                </span>
              </span>
              <span className={styles.sessionMeta}>
                {relativeTime(s.updatedAt)} · {s.mode} · {s.target === 'localstack' ? 'LocalStack' : 'AWS'}
                {s.changeCount ? ` · ${s.changeCount} file${s.changeCount === 1 ? '' : 's'}` : ''}
              </span>
            </button>
          ))}
          {sessions.data?.length === 0 && <div className={styles.emptySmall}>No sessions yet. Start one to let the agent work on this workspace.</div>}
          {sessions.error && <div className={styles.emptySmall}>{errorText(sessions.error)}</div>}
        </div>
      </aside>
      <section className={styles.main}>
        {selected ? (
          <AgentSessionView
            key={selected}
            sessionId={selected}
            status={status}
            onChanged={refresh}
            onDeleted={() => {
              onSelect(null);
              refresh();
            }}
          />
        ) : (
          <AgentNewSession
            workspaceId={workspaceId}
            status={status}
            onCreated={id => {
              onSelect(id);
              refresh();
            }}
          />
        )}
      </section>
    </div>
  );
};

const ModeTargetControls: React.FC<{
  mode: AgentMode;
  target: AgentTarget;
  onMode: (m: AgentMode) => void;
  onTarget: (t: AgentTarget) => void;
  status?: AgentStatus;
  disabled?: boolean;
}> = ({ mode, target, onMode, onTarget, status, disabled }) => (
  <div className={styles.controls}>
    <div className={styles.segment} title="Auto: file edits run immediately and can be reverted. Ask: every change waits for your approval. Real AWS applies always ask.">
      <button disabled={disabled} className={cls(styles.segBtn, mode === 'auto' && styles.segActive)} onClick={() => onMode('auto')}>
        ⚡ Auto
      </button>
      <button disabled={disabled} className={cls(styles.segBtn, mode === 'ask' && styles.segActive)} onClick={() => onMode('ask')}>
        ✋ Ask first
      </button>
    </div>
    <div className={styles.segment} title="Where Terraform runs and which account the AWS tools inspect">
      <button disabled={disabled} className={cls(styles.segBtn, target === 'aws' && styles.segActiveAws)} onClick={() => onTarget('aws')}>
        ☁️ AWS
      </button>
      <button
        disabled={disabled || status?.localStackEnabled === false}
        className={cls(styles.segBtn, target === 'localstack' && styles.segActive)}
        onClick={() => onTarget('localstack')}
        title={status?.localStackEnabled === false ? 'LocalStack is disabled on this server' : undefined}
      >
        🧪 LocalStack
      </button>
    </div>
  </div>
);

const AgentNewSession: React.FC<{ workspaceId: string; status?: AgentStatus; onCreated: (id: string) => void }> = ({ workspaceId, status, onCreated }) => {
  const [mode, setMode] = useState<AgentMode>('auto');
  const [target, setTarget] = useState<AgentTarget>('aws');
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const start = async (message: string) => {
    if (!message.trim() || busy) return;
    setBusy(true);
    setError(null);
    try {
      const session = await createAgentSession({ workspaceId, mode, target, message: message.trim() });
      onCreated(session.id);
    } catch (e) {
      setError(errorText(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className={styles.newSession}>
      <div className={styles.hero}>
        <div className={styles.heroTitle}>What should the agent do?</div>
        <div className={styles.heroText}>
          It reads and edits this workspace's Terraform files, runs validate and plan, and inspects the live AWS account with the workspace's
          credentials. {status?.allowRealAwsApply ? 'Applies to real AWS always wait for your approval.' : 'Applying to real AWS is disabled on this server; LocalStack applies are allowed.'}
        </div>
      </div>
      <ModeTargetControls mode={mode} target={target} onMode={setMode} onTarget={setTarget} status={status} />
      <div className={styles.starters}>
        {STARTER_PROMPTS.map(p => (
          <button key={p.label} className={styles.starter} disabled={busy} onClick={() => start(p.prompt)} title={p.prompt}>
            <span className={styles.starterIcon}>{p.icon}</span>
            <span className={styles.starterLabel}>{p.label}</span>
            <span className={styles.starterText}>{p.prompt}</span>
          </button>
        ))}
      </div>
      <Composer value={text} onChange={setText} onSend={() => start(text)} disabled={busy} placeholder="Describe a task, for example: enable versioning on every S3 bucket and plan the change" />
      {error && <div className={styles.errorBox}>{error}</div>}
    </div>
  );
};

const Composer: React.FC<{ value: string; onChange: (v: string) => void; onSend: () => void; disabled?: boolean; placeholder: string }> = ({
  value,
  onChange,
  onSend,
  disabled,
  placeholder,
}) => (
  <div className={styles.composer}>
    <textarea
      className={styles.textarea}
      value={value}
      rows={2}
      onChange={e => onChange(e.target.value)}
      onKeyDown={e => {
        if (e.key === 'Enter' && !e.shiftKey) {
          e.preventDefault();
          onSend();
        }
      }}
      placeholder={placeholder}
      disabled={disabled}
      aria-label="Message to the agent"
    />
    <button className={styles.sendBtn} onClick={onSend} disabled={disabled || !value.trim()} aria-label="Send">
      ➤
    </button>
  </div>
);

// ------------------------------------------------------------------------------------------------
// One session: live timeline (long poll), approvals, changes, controls
// ------------------------------------------------------------------------------------------------

function useAgentSession(sessionId: string) {
  const [events, setEvents] = useState<AgentEvent[]>([]);
  const [state, setState] = useState<AgentSessionState | null>(null);
  const [error, setError] = useState<string | null>(null);
  const after = useRef(0);

  useEffect(() => {
    let cancelled = false;
    const controller = new AbortController();
    const sleep = (ms: number) => new Promise(r => setTimeout(r, ms));
    (async () => {
      try {
        const detail = await getAgentSession(sessionId);
        if (cancelled) return;
        setEvents(detail.events ?? []);
        setState(detail);
        after.current = detail.lastSeq;
      } catch (e) {
        if (!cancelled) setError(errorText(e));
        return;
      }
      while (!cancelled) {
        try {
          const r = await getAgentEvents(sessionId, after.current, 20, controller.signal);
          if (cancelled) return;
          if (r.events.length > 0) {
            setEvents(prev => mergeEvents(prev, r.events));
            after.current = Math.max(after.current, ...r.events.map(e => e.seq));
          }
          setState(r);
          setError(null);
        } catch (e) {
          if (cancelled) return;
          setError(errorText(e));
          await sleep(3000);
        }
      }
    })();
    return () => {
      cancelled = true;
      controller.abort();
    };
  }, [sessionId]);

  const apply = (next: Partial<AgentSessionState>) => setState(prev => (prev ? { ...prev, ...next } : (next as AgentSessionState)));
  return { events, state, error, apply };
}

const AgentSessionView: React.FC<{ sessionId: string; status?: AgentStatus; onChanged: () => void; onDeleted: () => void }> = ({
  sessionId,
  status,
  onChanged,
  onDeleted,
}) => {
  const { events, state, error, apply } = useAgentSession(sessionId);
  const [text, setText] = useState('');
  const [actionError, setActionError] = useState<string | null>(null);
  const bottom = useRef<HTMLDivElement>(null);
  const items = useMemo(() => buildTimeline(events, state?.pendingApproval?.id), [events, state?.pendingApproval?.id]);
  const running = state?.status === 'running';
  const waiting = state?.status === 'waiting_approval';

  useEffect(() => {
    bottom.current?.scrollIntoView({ behavior: 'smooth', block: 'end' });
  }, [items.length, state?.status]);

  const act = async (fn: () => Promise<Partial<AgentSessionState> | void>) => {
    setActionError(null);
    try {
      const r = await fn();
      if (r) apply(r);
      onChanged();
    } catch (e) {
      setActionError(errorText(e));
    }
  };

  const send = () => {
    const message = text.trim();
    if (!message || running) return;
    setText('');
    act(() => sendAgentMessage(sessionId, message));
  };

  if (!state) {
    return <div className={styles.loading}>{error ?? 'Loading session…'}</div>;
  }

  const activeChanges = state.changes.filter(c => !c.reverted);
  return (
    <div className={styles.session}>
      <div className={styles.sessionHeader}>
        <div className={styles.sessionHeading}>
          <div className={styles.sessionName}>{state.title}</div>
          <div className={styles.sessionSub}>
            <StatusChip status={state.status} />
            {state.model && (
              <span>
                {state.provider} · {state.model}
              </span>
            )}
            {state.inputTokens + state.outputTokens > 0 && <span>{(state.inputTokens + state.outputTokens).toLocaleString()} tokens</span>}
          </div>
        </div>
        <ModeTargetControls
          mode={state.mode}
          target={state.target}
          status={status}
          disabled={running}
          onMode={m => act(() => updateAgentSession(sessionId, { mode: m }))}
          onTarget={t => act(() => updateAgentSession(sessionId, { target: t }))}
        />
        <div className={styles.headerActions}>
          {(running || waiting) && (
            <button className={styles.stopBtn} onClick={() => act(() => stopAgentSession(sessionId))}>
              ■ Stop
            </button>
          )}
          {!running && (
            <button
              className={styles.iconBtn}
              title="Delete session"
              onClick={() => {
                if (window.confirm('Delete this session? File changes stay as they are.')) act(async () => { await deleteAgentSession(sessionId); onDeleted(); });
              }}
            >
              🗑
            </button>
          )}
        </div>
      </div>

      <div className={styles.timeline}>
        {items.map(item => (
          <TimelineEntry key={item.key} item={item} sessionId={sessionId} state={state} onAct={act} />
        ))}
        {running && <div className={styles.working}><span className={styles.spinner} /> Working…</div>}
        <div ref={bottom} />
      </div>

      {(activeChanges.length > 0 || state.lastPlan) && (
        <div className={styles.summaryBar}>
          {activeChanges.length > 0 && (
            <span>
              📝 {activeChanges.length} file change{activeChanges.length === 1 ? '' : 's'}: {Array.from(new Set(activeChanges.map(c => c.path))).join(', ')}
            </span>
          )}
          {state.lastPlan && (
            <span className={styles.planChip}>
              📋 Saved plan ({state.lastPlan.target === 'localstack' ? 'LocalStack' : 'AWS'}): +{state.lastPlan.creates} ~{state.lastPlan.updates} −{state.lastPlan.destroys}
            </span>
          )}
        </div>
      )}

      {(error || actionError || (state.status === 'idle' && state.statusMessage)) && (
        <div className={styles.errorBox}>{actionError ?? error ?? state.statusMessage}</div>
      )}

      <Composer
        value={text}
        onChange={setText}
        onSend={send}
        disabled={running}
        placeholder={
          running ? 'The agent is working…' : waiting ? 'Approve or reject the action above, or send a new instruction instead' : 'Reply, or give the agent a new task'
        }
      />
    </div>
  );
};

const StatusChip: React.FC<{ status: string }> = ({ status }) => {
  const label: Record<string, string> = { running: 'Working', waiting_approval: 'Needs approval', idle: 'Idle', failed: 'Failed' };
  return <span className={cls(styles.statusChip, styles[`chip_${status}`])}>{label[status] ?? status}</span>;
};

// ------------------------------------------------------------------------------------------------
// Timeline entries
// ------------------------------------------------------------------------------------------------

const TimelineEntry: React.FC<{
  item: TimelineItem;
  sessionId: string;
  state: AgentSessionState;
  onAct: (fn: () => Promise<Partial<AgentSessionState> | void>) => Promise<void>;
}> = ({ item, sessionId, state, onAct }) => {
  switch (item.kind) {
    case 'user':
      return (
        <div className={styles.userRow}>
          <div className={styles.userBubble}>{item.event.text}</div>
        </div>
      );
    case 'assistant':
      return (
        <div className={styles.assistantRow}>
          <div className={styles.avatar}>🤖</div>
          <div className={styles.assistantBubble}>
            <MarkdownMessage content={item.event.text ?? ''} />
          </div>
        </div>
      );
    case 'tool':
      return <ToolCard call={item.call} result={item.result} />;
    case 'change': {
      const change = state.changes.find(c => c.id === item.event.changeId);
      const reverted = item.reverted || !!change?.reverted;
      return (
        <ChangeCard
          title={item.event.text ?? 'Changed a file'}
          diff={item.event.diff ?? change?.diff ?? ''}
          reverted={reverted}
          onRevert={
            change && !reverted
              ? () =>
                  onAct(async () => {
                    try {
                      return await revertAgentChange(sessionId, change.id);
                    } catch (e) {
                      const message = errorText(e);
                      if (message.includes('modified after') && window.confirm(`${message}\n\nRevert anyway and overwrite those edits?`))
                        return await revertAgentChange(sessionId, change.id, true);
                      throw e;
                    }
                  })
              : undefined
          }
        />
      );
    }
    case 'approval':
      return <ApprovalCard item={item} sessionId={sessionId} onAct={onAct} />;
    case 'note':
      return <NoteLine event={item.event} />;
  }
};

const firstLines = (text: string | null | undefined, n = 2) => {
  const lines = (text ?? '').split('\n').filter(l => l.trim());
  const head = lines.slice(0, n).join(' · ');
  return head.length > 220 ? head.slice(0, 220) + '…' : head;
};

const prettyJson = (json: string | null | undefined) => {
  if (!json) return '';
  try {
    return JSON.stringify(JSON.parse(json), null, 2);
  } catch {
    return json;
  }
};

const ToolCard: React.FC<{ call: AgentEvent; result?: AgentEvent }> = ({ call, result }) => {
  const [open, setOpen] = useState(false);
  const meta = toolMeta(call.tool);
  const failed = !!result?.isError;
  const args = summarizeArgs(call.tool, call.arguments);
  return (
    <div className={cls(styles.tool, styles[`tool_${meta.group}`], failed && styles.toolFailed)}>
      <button className={styles.toolHead} onClick={() => setOpen(o => !o)} aria-expanded={open}>
        <span className={styles.toolIcon}>{meta.icon}</span>
        <span className={styles.toolName}>{meta.label}</span>
        {args && <span className={styles.toolArgs}>{args}</span>}
        <span className={styles.toolState}>{!result ? <span className={styles.spinner} /> : failed ? '✗' : '✓'}</span>
        <span className={styles.chevron}>{open ? '▾' : '▸'}</span>
      </button>
      {!open && result && <div className={cls(styles.toolPreview, failed && styles.toolPreviewError)}>{firstLines(result.result)}</div>}
      {open && (
        <div className={styles.toolBody}>
          {call.arguments && call.arguments !== '{}' && (
            <>
              <div className={styles.label}>Arguments</div>
              <pre className={styles.pre}>{prettyJson(call.arguments)}</pre>
            </>
          )}
          {result && (
            <>
              <div className={styles.label}>Result</div>
              <pre className={cls(styles.pre, failed && styles.preError)}>{result.result}</pre>
            </>
          )}
        </div>
      )}
    </div>
  );
};

const DiffView: React.FC<{ diff: string }> = ({ diff }) => (
  <pre className={styles.diff}>
    {diff.split('\n').map((line, i) => (
      <div key={i} className={styles[`d_${diffLineKind(line)}`]}>
        {line || ' '}
      </div>
    ))}
  </pre>
);

const ChangeCard: React.FC<{ title: string; diff: string; reverted: boolean; onRevert?: () => void }> = ({ title, diff, reverted, onRevert }) => {
  const [open, setOpen] = useState(true);
  const stats = diffStats(diff);
  return (
    <div className={cls(styles.change, reverted && styles.changeReverted)}>
      <div className={styles.changeHead}>
        <span className={styles.changeTitle}>📝 {title}</span>
        <span className={styles.plus}>+{stats.added}</span>
        <span className={styles.minus}>−{stats.removed}</span>
        {reverted && <span className={styles.revertedTag}>reverted</span>}
        <span className={styles.spacer} />
        <button className={styles.linkBtn} onClick={() => setOpen(o => !o)}>
          {open ? 'Hide diff' : 'Show diff'}
        </button>
        {onRevert && (
          <button className={styles.revertBtn} onClick={onRevert}>
            ↶ Revert
          </button>
        )}
      </div>
      {open && diff && <DiffView diff={diff} />}
    </div>
  );
};

const ApprovalCard: React.FC<{
  item: Extract<TimelineItem, { kind: 'approval' }>;
  sessionId: string;
  onAct: (fn: () => Promise<Partial<AgentSessionState> | void>) => Promise<void>;
}> = ({ item, sessionId, onAct }) => {
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const risk = item.request.result ?? 'files';
  const detail = item.request.diff ?? '';
  const isDiff = /^(---|\+\+\+|@@)/m.test(detail);

  if (!item.pending) {
    const approved = item.resolution && !item.resolution.isError;
    return (
      <div className={cls(styles.note, approved ? styles.noteOk : item.resolution ? styles.noteWarn : undefined)}>
        {item.resolution ? (approved ? '✓ ' : '✗ ') : '… '}
        {item.request.text} {item.resolution ? `— ${item.resolution.text}` : '— not decided'}
      </div>
    );
  }

  const decide = async (approve: boolean) => {
    setBusy(true);
    await onAct(() => resolveAgentApproval(sessionId, item.request.approvalId!, approve, note.trim() || undefined));
    setBusy(false);
  };

  return (
    <div className={cls(styles.approval, risk === 'aws' && styles.approvalAws)}>
      <div className={styles.approvalHead}>
        <span className={styles.approvalBadge}>{risk === 'aws' ? '⚠ REAL AWS' : risk === 'state' ? '⚠ STATE CHANGE' : '✋ APPROVAL'}</span>
        <span className={styles.approvalTitle}>{item.request.text}</span>
      </div>
      {detail && (isDiff ? <DiffView diff={detail} /> : <pre className={styles.pre}>{detail}</pre>)}
      <div className={styles.approvalActions}>
        <input className={styles.noteInput} value={note} onChange={e => setNote(e.target.value)} placeholder="Optional note for the agent" disabled={busy} />
        <button className={styles.rejectBtn} disabled={busy} onClick={() => decide(false)}>
          Reject
        </button>
        <button className={cls(styles.approveBtn, risk === 'aws' && styles.approveAws)} disabled={busy} onClick={() => decide(true)}>
          {risk === 'aws' ? 'Approve apply' : 'Approve'}
        </button>
      </div>
    </div>
  );
};

const NoteLine: React.FC<{ event: AgentEvent }> = ({ event }) => {
  if (event.type === 'done') return <div className={cls(styles.note, styles.noteDone)}>✔ Finished</div>;
  if (event.type === 'error') return <div className={styles.errorBox}>⚠ {event.text}</div>;
  if (event.type === 'change_reverted') return <div className={cls(styles.note, styles.noteWarn)}>↶ {event.text}</div>;
  return <div className={styles.note}>{event.text}</div>;
};

export default AgentWorkbench;
