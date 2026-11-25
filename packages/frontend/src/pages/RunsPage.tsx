import React, { useState, useCallback } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate, useParams } from 'react-router-dom';
import { searchRunsAdvanced, listWorkspaces, getEnvironments, type RunSearchItem } from '../api/client';
import StatusBadge from '../components/common/StatusBadge';
import type { RunDisplayStatus } from '../types';
import styles from './RunsPage.module.css';

const STATUS_OPTIONS = ['Success', 'Failed', 'Running', 'Queued', 'Cancelled', 'TimedOut'] as const;
const PAGE_SIZES = [10, 25, 50, 100] as const;

type SortField = 'createdAt' | 'duration' | 'status';

function mapStatus(status: string): RunDisplayStatus {
  const map: Record<string, RunDisplayStatus> = {
    Running: 'Applying', Success: 'Applied', Failed: 'Errored',
    Cancelled: 'Cancelled', Queued: 'Planning', TimedOut: 'Errored',
  };
  return map[status] ?? 'Planning';
}

function formatDuration(ms: number | null): string {
  if (ms == null) return '—';
  if (ms < 1000) return `${ms}ms`;
  return `${(ms / 1000).toFixed(1)}s`;
}

const RunsPage: React.FC = () => {
  const navigate = useNavigate();
  const { orgSlug } = useParams<{ orgSlug: string }>();

  const [query, setQuery] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [dateFrom, setDateFrom] = useState('');
  const [dateTo, setDateTo] = useState('');
  const [workspaceFilter, setWorkspaceFilter] = useState('');
  const [envFilter, setEnvFilter] = useState('');
  const [sortBy, setSortBy] = useState<SortField>('createdAt');
  const [sortDir, setSortDir] = useState<'asc' | 'desc'>('desc');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);

  const { data: workspaces } = useQuery({
    queryKey: ['workspaces-list'],
    queryFn: () => listWorkspaces(),
  });

  const { data: environments } = useQuery({
    queryKey: ['environments'],
    queryFn: () => getEnvironments(),
  });

  const { data: searchResult, isLoading } = useQuery({
    queryKey: ['runs-search', query, statusFilter, dateFrom, dateTo, workspaceFilter, envFilter, sortBy, sortDir, page, pageSize],
    queryFn: () => searchRunsAdvanced({
      query: query || undefined,
      statuses: statusFilter ? [statusFilter] : undefined,
      dateFrom: dateFrom || undefined,
      dateTo: dateTo || undefined,
      workspaceId: workspaceFilter || undefined,
      environment: envFilter || undefined,
      sortBy,
      sortDir,
      page,
      pageSize,
    }),
  });

  const handleSort = useCallback((field: SortField) => {
    if (sortBy === field) {
      setSortDir(d => d === 'asc' ? 'desc' : 'asc');
    } else {
      setSortBy(field);
      setSortDir('desc');
    }
    setPage(1);
  }, [sortBy]);

  const items = searchResult?.items ?? [];
  const total = searchResult?.totalCount ?? 0;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));

  // Build workspace name lookup
  const wsNameMap = new Map<string, { name: string; id: string }>();
  workspaces?.forEach(ws => {
    if (ws.terraformDirectoryPath) {
      wsNameMap.set(ws.terraformDirectoryPath, { name: ws.name, id: ws.id });
    }
  });

  const sortIndicator = (field: SortField) => {
    if (sortBy !== field) return '';
    return sortDir === 'asc' ? ' ↑' : ' ↓';
  };

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <h1 className={styles.title}>Runs</h1>
      </div>

      <div className={styles.toolbar}>
        <input
          className={styles.searchInput}
          type="search"
          placeholder="Search runs…"
          value={query}
          onChange={e => { setQuery(e.target.value); setPage(1); }}
          aria-label="Search runs"
        />
        <select
          className={styles.filterSelect}
          value={statusFilter}
          onChange={e => { setStatusFilter(e.target.value); setPage(1); }}
          aria-label="Filter by status"
        >
          <option value="">All statuses</option>
          {STATUS_OPTIONS.map(s => <option key={s} value={s}>{s}</option>)}
        </select>
        <select
          className={styles.filterSelect}
          value={workspaceFilter}
          onChange={e => { setWorkspaceFilter(e.target.value); setPage(1); }}
          aria-label="Filter by workspace"
        >
          <option value="">All workspaces</option>
          {workspaces?.map(ws => <option key={ws.id} value={ws.id}>{ws.name}</option>)}
        </select>
        <select
          className={styles.filterSelect}
          value={envFilter}
          onChange={e => { setEnvFilter(e.target.value); setPage(1); }}
          aria-label="Filter by environment"
        >
          <option value="">All environments</option>
          {environments?.map(env => <option key={env.name} value={env.name}>{env.name}</option>)}
        </select>
        <input
          className={styles.filterInput}
          type="date"
          value={dateFrom}
          onChange={e => { setDateFrom(e.target.value); setPage(1); }}
          aria-label="Date from"
        />
        <input
          className={styles.filterInput}
          type="date"
          value={dateTo}
          onChange={e => { setDateTo(e.target.value); setPage(1); }}
          aria-label="Date to"
        />
      </div>

      {isLoading ? (
        <div className={styles.loading}>Loading runs…</div>
      ) : items.length === 0 ? (
        <div className={styles.empty}>No runs found. Try adjusting your filters.</div>
      ) : (
        <>
          <table className={styles.table}>
            <thead>
              <tr>
                <th>Run ID</th>
                <th>Workspace</th>
                <th>Environment</th>
                <th className={sortBy === 'status' ? styles.sortActive : ''} onClick={() => handleSort('status')}>
                  Status{sortIndicator('status')}
                </th>
                <th>Initiated By</th>
                <th className={sortBy === 'createdAt' ? styles.sortActive : ''} onClick={() => handleSort('createdAt')}>
                  Created{sortIndicator('createdAt')}
                </th>
                <th className={sortBy === 'duration' ? styles.sortActive : ''} onClick={() => handleSort('duration')}>
                  Duration{sortIndicator('duration')}
                </th>
              </tr>
            </thead>
            <tbody>
              {items.map((run: RunSearchItem) => {
                const wsInfo = run.sourceRef?.repository ? wsNameMap.get(run.sourceRef.repository) : null;
                return (
                  <tr key={run.id} onClick={() => {
                    if (wsInfo) navigate(`/app/${orgSlug || 'local'}/workspaces/${wsInfo.id}/runs/${run.id}`);
                  }} style={{ cursor: wsInfo ? 'pointer' : 'default' }}>
                    <td><span className={styles.runId}>{run.id.slice(0, 8)}</span></td>
                    <td>{wsInfo?.name ?? '—'}</td>
                    <td>{run.environment}</td>
                    <td><StatusBadge status={mapStatus(run.status)} size="sm" /></td>
                    <td>{run.initiatedBy}</td>
                    <td>{new Date(run.createdAt).toLocaleString()}</td>
                    <td>{formatDuration(run.durationMs)}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>

          <div className={styles.pagination}>
            <span>
              Showing {(page - 1) * pageSize + 1}–{Math.min(page * pageSize, total)} of {total}
            </span>
            <div className={styles.paginationControls}>
              <select
                className={styles.pageSizeSelect}
                value={pageSize}
                onChange={e => { setPageSize(Number(e.target.value)); setPage(1); }}
                aria-label="Page size"
              >
                {PAGE_SIZES.map(s => <option key={s} value={s}>{s} per page</option>)}
              </select>
              <button className={styles.pageBtn} disabled={page <= 1} onClick={() => setPage(p => p - 1)}>← Prev</button>
              <span>Page {page} of {totalPages}</span>
              <button className={styles.pageBtn} disabled={page >= totalPages} onClick={() => setPage(p => p + 1)}>Next →</button>
            </div>
          </div>
        </>
      )}
    </div>
  );
};

export default RunsPage;
