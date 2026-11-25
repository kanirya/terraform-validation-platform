import React, { useState, useMemo, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { listWorkspacesWithTags, getOrgTags, updateWorkspaceTags, ENVIRONMENT_TIERS, type WorkspaceDetail } from '../api/client';
import WorkspaceGrid from '../components/workspace/WorkspaceGrid';
import EnvironmentTierBadge from '../components/workspace/EnvironmentTierBadge';
import WorkspaceWizard from '../components/workspace/WorkspaceWizard';
import Table, { type Column } from '../components/common/Table';
import StatusBadge from '../components/common/StatusBadge';
import SkeletonScreen from '../components/common/SkeletonScreen';
import EmptyState from '../components/common/EmptyState';
import Button from '../components/common/Button';
import { useToast } from '../components/common/Toast';
import { useOrgRole } from '../hooks/useOrgRole';
import type { Workspace, ViewMode } from '../types';
import styles from './WorkspaceListPage.module.css';

const STATUS_OPTIONS = [
  '', 'Planning', 'Planned', 'Applying', 'Applied', 'Errored', 'Discarded', 'Cancelled',
] as const;

function mapWorkspaceDetail(ws: WorkspaceDetail): Workspace {
  return {
    id: ws.id,
    name: ws.name,
    environment: ws.environmentName,
    environmentTier: ws.environmentTier ?? 'development',
    resourceCount: 0,
    terraformVersion: 'latest',
    executionMode: 'plan-only',
    tags: (ws as any).tags ?? [],
    lastUpdated: ws.updatedAt,
    locked: false,
    terraformDirectoryPath: ws.terraformDirectoryPath,
    tfvarsFilePath: ws.tfvarsFilePath,
  };
}

const WorkspaceListPage: React.FC = () => {
  const navigate = useNavigate();
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const queryClient = useQueryClient();
  const { isOperator, isAdmin } = useOrgRole();
  const { addToast } = useToast();
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [tierFilter, setTierFilter] = useState('');
  const [tagFilter, setTagFilter] = useState('');
  const [view, setView] = useState<ViewMode>('grid');
  const [wizardOpen, setWizardOpen] = useState(false);

  // Bulk selection state
  const [selectedIds, setSelectedIds] = useState<Set<string>>(new Set());
  const [showBulkTag, setShowBulkTag] = useState(false);
  const [bulkTagInput, setBulkTagInput] = useState('');
  const [bulkTagSuggestions, setBulkTagSuggestions] = useState<string[]>([]);
  const [bulkTagLoading, setBulkTagLoading] = useState(false);

  // Server-side tag + environment tier filtering (Requirement 6.5)
  const serverTags = tagFilter ? [tagFilter] : undefined;
  const { data: rawWorkspaces, isLoading } = useQuery({
    queryKey: ['workspaces', serverTags, tierFilter],
    queryFn: () => listWorkspacesWithTags(undefined, serverTags, tierFilter || undefined),
  });

  const workspaces = useMemo(() => rawWorkspaces?.map(mapWorkspaceDetail) ?? [], [rawWorkspaces]);

  // Fetch org tags for the filter dropdown
  const { data: orgTags } = useQuery({
    queryKey: ['org-tags'],
    queryFn: () => getOrgTags(),
  });
  const allTags = orgTags ?? [];

  const filtered = useMemo(() => {
    return workspaces.filter((ws) => {
      if (search && !ws.name.toLowerCase().includes(search.toLowerCase())) return false;
      if (statusFilter && ws.lastRunStatus !== statusFilter) return false;
      return true;
    });
  }, [workspaces, search, statusFilter]);

  // Bulk tag autocomplete
  useEffect(() => {
    if (!bulkTagInput.trim()) { setBulkTagSuggestions([]); return; }
    const timer = setTimeout(async () => {
      try {
        const suggestions = await getOrgTags(bulkTagInput);
        setBulkTagSuggestions(suggestions.slice(0, 8));
      } catch { setBulkTagSuggestions([]); }
    }, 200);
    return () => clearTimeout(timer);
  }, [bulkTagInput]);

  const toggleSelect = (id: string) => {
    setSelectedIds(prev => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id); else next.add(id);
      return next;
    });
  };

  const toggleSelectAll = () => {
    if (selectedIds.size === filtered.length) {
      setSelectedIds(new Set());
    } else {
      setSelectedIds(new Set(filtered.map(ws => ws.id)));
    }
  };

  const handleBulkAddTag = async (tag: string) => {
    const t = tag.trim().toLowerCase();
    if (!t) return;
    setBulkTagLoading(true);
    const failed: string[] = [];
    for (const id of selectedIds) {
      const ws = workspaces.find(w => w.id === id);
      if (!ws) continue;
      const newTags = ws.tags.includes(t) ? ws.tags : [...ws.tags, t];
      try {
        await updateWorkspaceTags(id, newTags);
      } catch {
        failed.push(ws.name);
      }
    }
    setBulkTagLoading(false);
    setShowBulkTag(false);
    setBulkTagInput('');
    setBulkTagSuggestions([]);
    setSelectedIds(new Set());
    queryClient.invalidateQueries({ queryKey: ['workspaces'] });
    queryClient.invalidateQueries({ queryKey: ['org-tags'] });
    if (failed.length > 0) {
      addToast({ type: 'error', message: `Failed to tag: ${failed.join(', ')}` });
    } else {
      addToast({ type: 'success', message: `Tag "${t}" added to ${selectedIds.size} workspace(s)` });
    }
  };

  const handleSelect = (id: string) => navigate(`/app/${orgSlug || 'local'}/workspaces/${id}`);

  const columns: Column<Workspace>[] = [
    ...(isAdmin ? [{
      key: 'select' as const,
      header: (
        <input type="checkbox" checked={selectedIds.size === filtered.length && filtered.length > 0} onChange={toggleSelectAll} aria-label="Select all" />
      ) as any,
      render: (ws: Workspace) => (
        <input type="checkbox" checked={selectedIds.has(ws.id)} onChange={(e) => { e.stopPropagation(); toggleSelect(ws.id); }} onClick={e => e.stopPropagation()} aria-label={`Select ${ws.name}`} />
      ),
    }] : []),
    { key: 'name', header: 'Name', sortable: true, render: (ws: Workspace) => ws.name, sortValue: (ws: Workspace) => ws.name },
    { key: 'environment', header: 'Environment', sortable: true, render: (ws: Workspace) => <EnvironmentTierBadge tier={ws.environmentTier} />, sortValue: (ws: Workspace) => ws.environmentTier },
    { key: 'tfDir', header: 'TF Directory', render: (ws: Workspace) => ws.terraformDirectoryPath ?? '—' },
    { key: 'status', header: 'Status', render: (ws: Workspace) => ws.lastRunStatus ? <StatusBadge status={ws.lastRunStatus} size="sm" /> : '—' },
    { key: 'resources', header: 'Resources', sortable: true, render: (ws: Workspace) => ws.resourceCount, sortValue: (ws: Workspace) => ws.resourceCount },
    { key: 'version', header: 'TF Version', render: (ws: Workspace) => ws.terraformVersion },
    { key: 'mode', header: 'Mode', render: (ws: Workspace) => ws.executionMode },
    { key: 'updated', header: 'Updated', sortable: true, render: (ws: Workspace) => new Date(ws.lastUpdated).toLocaleDateString(), sortValue: (ws: Workspace) => ws.lastUpdated },
  ];

  if (isLoading) return <SkeletonScreen variant="workspace-list" />;

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <h1 className={styles.title}>Workspaces</h1>
        <div style={{ display: 'flex', gap: 'var(--space-2)', alignItems: 'center' }}>
          {isAdmin && selectedIds.size > 0 && (
            <div style={{ position: 'relative' }}>
              <Button variant="secondary" onClick={() => setShowBulkTag(!showBulkTag)} loading={bulkTagLoading}>
                Add Tag ({selectedIds.size})
              </Button>
              {showBulkTag && (
                <div style={{ position: 'absolute', top: '100%', right: 0, marginTop: 4, background: 'var(--surface-bg)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-md)', padding: 'var(--space-3)', zIndex: 20, width: 250 }}>
                  <input
                    type="text"
                    value={bulkTagInput}
                    onChange={e => setBulkTagInput(e.target.value)}
                    onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); handleBulkAddTag(bulkTagInput); } }}
                    placeholder="Enter tag name…"
                    autoFocus
                    style={{ width: '100%', padding: 'var(--space-2) var(--space-3)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-md)', fontSize: 'var(--font-size-sm)', fontFamily: 'inherit', background: 'var(--frosted)', color: 'var(--text-primary)' }}
                    aria-label="Bulk add tag"
                  />
                  {bulkTagSuggestions.length > 0 && (
                    <div style={{ marginTop: 4, maxHeight: 120, overflowY: 'auto' }}>
                      {bulkTagSuggestions.map(s => (
                        <button key={s} onClick={() => handleBulkAddTag(s)} style={{ display: 'block', width: '100%', textAlign: 'left', padding: 'var(--space-1) var(--space-2)', border: 'none', background: 'transparent', color: 'var(--text-primary)', cursor: 'pointer', fontSize: 'var(--font-size-sm)', fontFamily: 'inherit' }}>{s}</button>
                      ))}
                    </div>
                  )}
                </div>
              )}
            </div>
          )}
          {isOperator && <Button variant="primary" onClick={() => setWizardOpen(true)}>+ New Workspace</Button>}
        </div>
      </div>

      <div className={styles.toolbar}>
        <input
          className={styles.searchInput}
          type="search"
          placeholder="Search workspaces…"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          aria-label="Search workspaces"
        />
        <select
          className={styles.filterSelect}
          value={statusFilter}
          onChange={(e) => setStatusFilter(e.target.value)}
          aria-label="Filter by status"
        >
          <option value="">All statuses</option>
          {STATUS_OPTIONS.filter(Boolean).map((s) => (
            <option key={s} value={s}>{s}</option>
          ))}
        </select>
        <select
          className={styles.filterSelect}
          value={tierFilter}
          onChange={(e) => setTierFilter(e.target.value)}
          aria-label="Filter by environment tier"
        >
          <option value="">All environments</option>
          {ENVIRONMENT_TIERS.map((t) => (
            <option key={t} value={t}>{t.charAt(0).toUpperCase() + t.slice(1)}</option>
          ))}
        </select>
        <select
          className={styles.filterSelect}
          value={tagFilter}
          onChange={(e) => setTagFilter(e.target.value)}
          aria-label="Filter by tag"
        >
          <option value="">All tags</option>
          {allTags.map((t) => (
            <option key={t} value={t}>{t}</option>
          ))}
        </select>
        <div className={styles.viewToggle} role="group" aria-label="View mode">
          <button
            className={`${styles.viewBtn} ${view === 'grid' ? styles.viewBtnActive : ''}`}
            onClick={() => setView('grid')}
            aria-pressed={view === 'grid'}
          >
            Grid
          </button>
          <button
            className={`${styles.viewBtn} ${view === 'list' ? styles.viewBtnActive : ''}`}
            onClick={() => setView('list')}
            aria-pressed={view === 'list'}
          >
            List
          </button>
        </div>
      </div>

      {filtered.length === 0 ? (
        <EmptyState
          title="No workspaces found"
          description={search || statusFilter || tierFilter || tagFilter ? 'Try adjusting your filters.' : 'Create your first workspace to get started.'}
          actionLabel={!search && !statusFilter && !tierFilter && !tagFilter && isOperator ? 'New Workspace' : undefined}
          onAction={!search && !statusFilter && !tierFilter && !tagFilter && isOperator ? () => setWizardOpen(true) : undefined}
        />
      ) : view === 'grid' ? (
        <WorkspaceGrid workspaces={filtered} onSelect={handleSelect} />
      ) : (
        <Table columns={columns} data={filtered} rowKey={(ws) => ws.id} onRowClick={(ws) => handleSelect(ws.id)} />
      )}

      <WorkspaceWizard open={wizardOpen} onClose={() => setWizardOpen(false)} />
    </div>
  );
};

export default WorkspaceListPage;
