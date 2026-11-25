import React, { useState } from 'react';
import { useNavigate, useParams, Link } from 'react-router-dom';
import { useDashboard } from '../hooks/useDashboard';
import { useOrgRole } from '../hooks/useOrgRole';
import { triggerWorkspaceRun } from '../api/client';
import type { DashboardResponse, RecentRunDto, DashboardAuditEntryDto } from '../api/client';
import styles from './Dashboard.module.css';

function formatDuration(ms: number | null): string {
  if (ms == null) return '—';
  if (ms < 1000) return `${ms}ms`;
  const s = Math.round(ms / 1000);
  if (s < 60) return `${s}s`;
  const m = Math.floor(s / 60);
  const rem = s % 60;
  return `${m}m ${rem}s`;
}

function timeAgo(dateStr: string): string {
  const diff = Date.now() - new Date(dateStr).getTime();
  const mins = Math.floor(diff / 60000);
  if (mins < 1) return 'just now';
  if (mins < 60) return `${mins}m ago`;
  const hrs = Math.floor(mins / 60);
  if (hrs < 24) return `${hrs}h ago`;
  const days = Math.floor(hrs / 24);
  return `${days}d ago`;
}

const STATUS_COLORS: Record<string, string> = {
  Success: '#30a46c',
  Failed: '#e5484d',
  TimedOut: '#e5484d',
  Running: '#0099ff',
  Queued: '#6e6e6e',
  Cancelled: '#6e6e6e',
};

export default function Dashboard() {
  const { data, isLoading, isError, error, refetch } = useDashboard();
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const basePath = `/app/${orgSlug || 'local'}`;

  if (isLoading) return <DashboardSkeleton />;
  if (isError) return <DashboardError message={(error as Error)?.message} onRetry={refetch} />;
  if (!data) return null;

  const isEmpty = data.workspaceHealth.total === 0;
  if (isEmpty) return <DashboardEmpty basePath={basePath} />;

  return (
    <div className={styles.dashboard}>
      <div className={styles.header}>
        <h2 className={styles.title}>Dashboard</h2>
      </div>
      <StatusCards health={data.workspaceHealth} />
      <div className={styles.grid2col}>
        <RecentRuns runs={data.recentRuns} basePath={basePath} />
        <QuickActions data={data} basePath={basePath} />
      </div>
      <div className={styles.grid2even}>
        <ResourceSummary summary={data.resourceSummary} />
        <CostOverview cost={data.costOverview} />
      </div>
      {data.teamActivity && <TeamActivity activity={data.teamActivity} />}
    </div>
  );
}

/* ---------- Status Cards ---------- */
function StatusCards({ health }: { health: DashboardResponse['workspaceHealth'] }) {
  const cards = [
    { label: 'Total', value: health.total, color: '#0099ff' },
    { label: 'Healthy', value: health.healthy, color: '#30a46c' },
    { label: 'Errored', value: health.errored, color: '#e5484d' },
    { label: 'Running', value: health.running, color: '#0099ff' },
    { label: 'Idle', value: health.idle, color: '#6e6e6e' },
  ];
  return (
    <div className={styles.statusRow}>
      {cards.map(c => (
        <div key={c.label} className={c.label === 'Total' ? styles.totalCard : styles.statusCard}>
          <div className={styles.statusLabel}>{c.label}</div>
          <div className={c.label === 'Total' ? styles.totalValue : styles.statusValue}
               style={c.label !== 'Total' ? { color: c.color } : undefined}>
            {c.value}
          </div>
        </div>
      ))}
    </div>
  );
}

/* ---------- Recent Runs ---------- */
function RecentRuns({ runs, basePath }: { runs: RecentRunDto[]; basePath: string }) {
  const navigate = useNavigate();
  return (
    <div className={styles.card}>
      <h3 className={styles.cardTitle}>Recent Runs</h3>
      {runs.length === 0 ? (
        <p className={styles.emptyText}>No runs yet</p>
      ) : (
        <ul className={styles.runList}>
          {runs.map(r => (
            <li key={r.runId} className={styles.runItem}
                onClick={() => navigate(`${basePath}/workspaces/${r.workspaceId}/runs/${r.runId}`)}>
              <span className={styles.runWorkspace}>{r.workspaceName}</span>
              <span className={styles.runBadge}
                    style={{ background: STATUS_COLORS[r.status] || '#6e6e6e', color: '#fff' }}>
                {r.status}
              </span>
              <span className={styles.runMeta}>{formatDuration(r.durationMs)}</span>
              <span className={styles.runMeta}>{r.initiatedBy}</span>
              <span className={styles.runMeta}>{timeAgo(r.createdAt)}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/* ---------- Quick Actions ---------- */
function QuickActions({ data, basePath }: { data: DashboardResponse; basePath: string }) {
  const { hasRole } = useOrgRole();
  const [triggeringId, setTriggeringId] = useState<string | null>(null);
  const navigate = useNavigate();

  const handleTrigger = async (wsId: string) => {
    if (!wsId) return;
    setTriggeringId(wsId);
    try {
      const { runId } = await triggerWorkspaceRun(wsId);
      navigate(`${basePath}/workspaces/${wsId}/runs/${runId}`);
    } catch { /* ignore */ }
    finally { setTriggeringId(null); }
  };

  return (
    <div className={styles.card}>
      <h3 className={styles.cardTitle}>Quick Actions</h3>
      <div className={styles.quickActions}>
        <Link to={`${basePath}/workspaces`} className={styles.actionBtn}>+ New Workspace</Link>
        {hasRole('operator') && (
          <select className={styles.triggerSelect}
                  value=""
                  disabled={triggeringId !== null}
                  onChange={e => handleTrigger(e.target.value)}>
            <option value="">🚀 Trigger Run…</option>
            {data.recentWorkspaces.map(ws => (
              <option key={ws.workspaceId} value={ws.workspaceId}>{ws.workspaceName}</option>
            ))}
          </select>
        )}
        {data.recentWorkspaces.length > 0 && (
          <div>
            <h4 className={styles.subTitle}>Recent Workspaces</h4>
            <ul className={styles.recentWsList}>
              {data.recentWorkspaces.map(ws => (
                <li key={ws.workspaceId} className={styles.recentWsItem}>
                  <Link to={`${basePath}/workspaces/${ws.workspaceId}`} className={styles.recentWsLink}>
                    {ws.workspaceName}
                  </Link>
                </li>
              ))}
            </ul>
          </div>
        )}
      </div>
    </div>
  );
}

/* ---------- Resource Summary ---------- */
function ResourceSummary({ summary }: { summary: DashboardResponse['resourceSummary'] }) {
  return (
    <div className={styles.card}>
      <h3 className={styles.cardTitle}>Resource Summary</h3>
      <div className={styles.resourceTotal}>{summary.totalResources.toLocaleString()}</div>
      {summary.totalResources === 0 ? (
        <p className={styles.emptyText}>No resource data from successful runs yet</p>
      ) : (
        <ul className={styles.resourceTypeList}>
          {summary.topResourceTypes.map((rt: any) => (
            <li key={rt.type} className={styles.resourceTypeItem}>
              <span>{rt.type}</span>
              <span className={styles.resourceTypeCount}>{rt.count}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/* ---------- Cost Overview ---------- */
function CostOverview({ cost }: { cost: DashboardResponse['costOverview'] }) {
  if (cost.totalMonthlyCost === 0 && cost.topWorkspaces.length === 0) return null;
  return (
    <div className={styles.card}>
      <h3 className={styles.cardTitle}>Cost Overview</h3>
      <div className={styles.costTotal}>${cost.totalMonthlyCost.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}</div>
      <div className={styles.costCurrency}>{cost.currency} / month</div>
      <ul className={styles.costList}>
        {cost.topWorkspaces.map((ws: any) => (
          <li key={ws.workspaceId} className={styles.costItem}>
            <span>{ws.workspaceName}</span>
            <span className={styles.costAmount}>${ws.monthlyCost.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

/* ---------- Team Activity (admin only) ---------- */
function TeamActivity({ activity }: { activity: NonNullable<DashboardResponse['teamActivity']> }) {
  return (
    <div className={styles.teamActivitySection}>
      <div className={styles.grid2even}>
        <div className={styles.card}>
          <h3 className={styles.cardTitle}>Team Activity</h3>
          <div className={styles.memberCount}>{activity.activeMemberCount}</div>
          <div className={styles.memberLabel}>Active Members</div>
          <div className={styles.subSection}>
            <h4 className={styles.subTitle}>Recent Audit Entries</h4>
            <AuditList entries={activity.recentAuditEntries} />
          </div>
        </div>
        <div className={styles.card}>
          <h3 className={styles.cardTitle}>Recent Permission Changes</h3>
          <AuditList entries={activity.recentPermissionChanges} />
        </div>
      </div>
    </div>
  );
}

function AuditList({ entries }: { entries: DashboardAuditEntryDto[] }) {
  if (entries.length === 0) return <p className={styles.emptyText}>No entries</p>;
  return (
    <ul className={styles.auditList}>
      {entries.map((e, i) => (
        <li key={i} className={styles.auditItem}>
          <span className={styles.auditAction}>{e.action}</span>{' '}
          <span className={styles.auditActor}>by {e.actorName}</span>
          {e.targetUserName && <span className={styles.auditActor}> → {e.targetUserName}</span>}
          {e.teamName && <span className={styles.auditActor}> ({e.teamName})</span>}
          <br />
          <span className={styles.auditTime}>{timeAgo(e.timestamp)}</span>
        </li>
      ))}
    </ul>
  );
}

/* ---------- Loading / Error / Empty States ---------- */
function DashboardSkeleton() {
  return (
    <div className={styles.dashboard}>
      <div className={styles.header}><h2 className={styles.title}>Dashboard</h2></div>
      <div className={styles.statusRow}>
        {[1, 2, 3, 4, 5].map(i => <div key={i} className={styles.skeleton} />)}
      </div>
      <div className={styles.grid2col}>
        <div className={styles.skeleton} style={{ height: 200 }} />
        <div className={styles.skeleton} style={{ height: 200 }} />
      </div>
      <div className={styles.grid2even}>
        <div className={styles.skeleton} style={{ height: 160 }} />
        <div className={styles.skeleton} style={{ height: 160 }} />
      </div>
    </div>
  );
}

function DashboardError({ message, onRetry }: { message?: string; onRetry: () => void }) {
  return (
    <div className={styles.dashboard}>
      <div className={styles.errorState}>
        <p className={styles.errorMsg}>{message || 'Failed to load dashboard'}</p>
        <button className={styles.retryBtn} onClick={onRetry}>Retry</button>
      </div>
    </div>
  );
}

function DashboardEmpty({ basePath }: { basePath: string }) {
  return (
    <div className={styles.dashboard}>
      <div className={styles.header}><h2 className={styles.title}>Dashboard</h2></div>
      <div className={styles.emptyState}>
        <p className={styles.emptyMsg}>No workspaces yet</p>
        <Link to={`${basePath}/workspaces`} className={styles.actionBtn}>
          Create your first workspace
        </Link>
      </div>
    </div>
  );
}
