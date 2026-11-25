import React, { useState, useMemo } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { listWorkspaceRuns, type Run } from '../api/client';
import StatusBadge from '../components/common/StatusBadge';
import SkeletonScreen from '../components/common/SkeletonScreen';
import EmptyState from '../components/common/EmptyState';
import type { RunDisplayStatus } from '../types';
import styles from './RunsTab.module.css';

interface RunsTabProps {
  workspaceId: string;
  environmentName?: string;
}

const STATUS_OPTIONS = ['', 'Running', 'Success', 'Failed', 'Cancelled', 'Queued', 'PolicyFailed', 'PolicyOverrideRequired'] as const;

function mapStatus(run: Run): RunDisplayStatus {
  if (run.applyStatus === 'success') return 'Applied';
  if (run.applyStatus === 'failed') return 'Errored';
  if (run.applyStatus === 'running') return 'Applying';
  const map: Record<string, RunDisplayStatus> = {
    Running: 'Planning', Success: 'Planned', Failed: 'Errored',
    Cancelled: 'Cancelled', Queued: 'Planning', TimedOut: 'Errored',
    PolicyFailed: 'Policy Failed', PolicyOverrideRequired: 'Needs Override',
  };
  return map[run.status] ?? 'Planning';
}

function runLabel(run: Run): string {
  if (run.applyStatus === 'success') return 'Applied';
  if (run.applyStatus === 'failed') return 'Apply Failed';
  if (run.applyStatus === 'running') return 'Applying...';
  if (run.status === 'Success') return 'Plan Only';
  if (run.status === 'Failed') return 'Plan Failed';
  if (run.status === 'PolicyFailed') return 'Policy Failed';
  if (run.status === 'PolicyOverrideRequired') return 'Needs Override';
  if (run.status === 'Cancelled') return 'Cancelled';
  if (run.status === 'Running' || run.status === 'Queued') return 'Running...';
  return run.status;
}

const RunsTab: React.FC<RunsTabProps> = ({ workspaceId }) => {
  const navigate = useNavigate();
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const basePath = `/app/${orgSlug || 'local'}`;
  const [statusFilter, setStatusFilter] = useState('');
  const { data: runs, isLoading } = useQuery({
    queryKey: ['workspace-runs', workspaceId],
    queryFn: () => listWorkspaceRuns(workspaceId),
    enabled: !!workspaceId,
    refetchInterval: 5000,
  });

  const filtered = useMemo(() => {
    if (!runs) return [];
    return runs.filter((r) => {
      if (statusFilter && r.status !== statusFilter) return false;
      return true;
    });
  }, [runs, statusFilter]);

  // Find the latest run that can be applied (successful plan, not yet applied)
  const latestAppliableRunId = useMemo(() => {
    if (!filtered.length) return null;
    const latest = filtered[0]; // runs are sorted by createdAt desc
    if (latest.status === 'Success' && !latest.applyStatus) return latest.id;
    return null;
  }, [filtered]);

  if (isLoading) return <SkeletonScreen variant="run-list" />;

  return (
    <div>
      <div className={styles.toolbar}>
        <select className={styles.filterSelect} value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)} aria-label="Filter by status">
          <option value="">All statuses</option>
          {STATUS_OPTIONS.filter(Boolean).map((s) => <option key={s} value={s}>{s}</option>)}
        </select>
        <div className={styles.spacer} />
      </div>

      {filtered.length === 0 ? (
        <EmptyState
          title="No runs found"
          description="Queue a plan to start your first run."
          actionLabel="Queue Plan"
          onAction={() => {}}
        />
      ) : (
        <div className={styles.timeline}>
          {filtered.map((run, idx) => {
            const isApplied = run.applyStatus === 'success';
            const isApplyFailed = run.applyStatus === 'failed';
            const isLatestAppliable = run.id === latestAppliableRunId;
            const label = runLabel(run);

            return (
              <div
                key={run.id}
                className={styles.runEntry}
                onClick={() => navigate(`${basePath}/workspaces/${workspaceId}/runs/${run.id}`)}
                onKeyDown={(e) => { if (e.key === 'Enter') navigate(`${basePath}/workspaces/${workspaceId}/runs/${run.id}`); }}
                role="button"
                tabIndex={0}
              >
                <div className={styles.runLeft}>
                  <span className={styles.runId}>{run.id.slice(0, 8)}</span>
                  <StatusBadge status={mapStatus(run)} size="sm" />
                  <span className={styles.runLabel} style={{
                    color: isApplied ? 'var(--color-success)' : isApplyFailed ? 'var(--color-error)' : 'var(--text-muted)',
                  }}>{label}</span>
                </div>
                <div className={styles.runRight}>
                  {isLatestAppliable && (
                    <span className={styles.appliableBadge}>Ready to Apply</span>
                  )}
                  <span className={styles.runTime}>{new Date(run.createdAt).toLocaleString()}</span>
                  <span className={styles.runDuration}>{run.durationMs ? `${(run.durationMs / 1000).toFixed(1)}s` : '—'}</span>
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
};

export default RunsTab;
