import React, { useState, useEffect } from 'react';
import { getWorkspaceState, syncWorkspaceState, resetWorkspaceState, type StateData, type StateResource } from '../api/client';
import Button from '../components/common/Button';
import SkeletonScreen from '../components/common/SkeletonScreen';
import styles from './StateTab.module.css';

interface StateTabProps {
  workspaceId: string;
}

const StateTab: React.FC<StateTabProps> = ({ workspaceId }) => {
  const [state, setState] = useState<StateData | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [expandedResources, setExpandedResources] = useState<Set<string>>(new Set());
  const [searchQuery, setSearchQuery] = useState('');
  const [filterType, setFilterType] = useState('');
  const [activeView, setActiveView] = useState<'resources' | 'outputs'>('resources');
  const [syncing, setSyncing] = useState(false);
  const [syncLogs, setSyncLogs] = useState<string[]>([]);
  const [syncError, setSyncError] = useState<string | null>(null);
  const [showSyncLogs, setShowSyncLogs] = useState(false);

  const fetchState = async () => {
    setLoading(true);
    setError(null);
    try {
      const data = await getWorkspaceState(workspaceId);
      setState(data);
    } catch (err: any) {
      setError(err?.message ?? 'Failed to load state');
    }
    setLoading(false);
  };

  useEffect(() => { fetchState(); }, [workspaceId]);

  const handleSync = async () => {
    setSyncing(true);
    setSyncError(null);
    setSyncLogs([]);
    setShowSyncLogs(true);
    try {
      const result = await syncWorkspaceState(workspaceId);
      setSyncLogs(result.logs);
      if (!result.success) {
        setSyncError(result.error ?? `Failed at ${result.stage}`);
      } else {
        // Refresh state after successful sync
        await fetchState();
      }
    } catch (err: any) {
      setSyncError(err?.message ?? 'Sync failed');
    }
    setSyncing(false);
  };

  const toggleResource = (address: string) => {
    setExpandedResources(prev => {
      const next = new Set(prev);
      next.has(address) ? next.delete(address) : next.add(address);
      return next;
    });
  };

  const expandAll = () => {
    if (!state?.resources) return;
    setExpandedResources(new Set(state.resources.map(r => r.address)));
  };

  const collapseAll = () => setExpandedResources(new Set());

  if (loading) return <SkeletonScreen variant="table" rows={5} columns={3} />;
  if (error) return <div className={styles.error}>⚠ {error} <Button variant="secondary" size="sm" onClick={fetchState}>Retry</Button></div>;
  if (!state?.hasState) return (
    <div className={styles.empty}>
      <span className={styles.emptyIcon}>📦</span>
      <h3>No State File</h3>
      <p>{state?.message ?? 'Sync state from AWS to discover existing resources, or run terraform apply to create new ones.'}</p>
      <div style={{ marginTop: 'var(--space-4)', display: 'flex', gap: 'var(--space-3)', justifyContent: 'center', flexWrap: 'wrap' }}>
        <Button variant="primary" onClick={handleSync} loading={syncing}>
          ↻ Sync State from AWS
        </Button>
        <Button variant="danger" size="sm" onClick={async () => {
          if (!confirm('Reset workspace state? This clears all state files and unlocks the workspace. You will need to re-apply to recreate state.')) return;
          try { await resetWorkspaceState(workspaceId); await fetchState(); } catch {}
        }}>
          Reset State
        </Button>
      </div>
      {showSyncLogs && (
        <div className={styles.syncPanel}>
          <h4 className={styles.syncTitle}>{syncing ? '↻ Syncing state...' : syncError ? '✕ Sync failed' : '✓ Sync complete'}</h4>
          {syncError && <div className={styles.syncError}>{syncError}</div>}
          <pre className={styles.syncLogs}>{syncLogs.join('\n')}</pre>
        </div>
      )}
    </div>
  );
  if (state.error) return <div className={styles.error}>⚠ {state.error}</div>;

  const resources = state.resources ?? [];
  const outputs = state.outputs ?? {};
  const resourceTypes = [...new Set(resources.map(r => r.type))].sort();

  const filtered = resources.filter(r => {
    if (searchQuery && !r.address.toLowerCase().includes(searchQuery.toLowerCase()) && !r.type.toLowerCase().includes(searchQuery.toLowerCase())) return false;
    if (filterType && r.type !== filterType) return false;
    return true;
  });

  const dataResources = filtered.filter(r => r.mode === 'data');
  const managedResources = filtered.filter(r => r.mode === 'managed');

  return (
    <div className={styles.container} role="region" aria-label="State">
      {/* State metadata bar */}
      <div className={styles.metaBar}>
        <div className={styles.metaItems}>
          <div className={styles.metaItem}>
            <span className={styles.metaLabel}>Resources</span>
            <span className={styles.metaValue}>{state.resourceCount}</span>
          </div>
          <div className={styles.metaItem}>
            <span className={styles.metaLabel}>Outputs</span>
            <span className={styles.metaValue}>{state.outputCount}</span>
          </div>
          <div className={styles.metaItem}>
            <span className={styles.metaLabel}>Terraform</span>
            <span className={styles.metaValue}>{state.metadata?.terraformVersion ?? '—'}</span>
          </div>
          <div className={styles.metaItem}>
            <span className={styles.metaLabel}>Serial</span>
            <span className={styles.metaValue}>{state.metadata?.serial ?? '—'}</span>
          </div>
          <div className={styles.metaItem}>
            <span className={styles.metaLabel}>Last Modified</span>
            <span className={styles.metaValue}>{state.metadata?.lastModified ? new Date(state.metadata.lastModified).toLocaleString() : '—'}</span>
          </div>
        </div>
        <Button variant="secondary" size="sm" onClick={fetchState}>↻ Refresh</Button>
        <Button variant="primary" size="sm" onClick={handleSync} loading={syncing}>↻ Sync from AWS</Button>
      </div>

      {/* Sync logs panel */}
      {showSyncLogs && (
        <div className={styles.syncPanel}>
          <div className={styles.syncHeader}>
            <h4 className={styles.syncTitle}>{syncing ? '↻ Syncing state from AWS...' : syncError ? '✕ Sync failed' : '✓ State synced'}</h4>
            <button className={styles.syncClose} onClick={() => setShowSyncLogs(false)}>✕</button>
          </div>
          {syncError && <div className={styles.syncError}>⚠ {syncError}</div>}
          <pre className={styles.syncLogs}>{syncLogs.join('\n')}</pre>
        </div>
      )}

      {/* View toggle */}
      <div className={styles.toolbar}>
        <div className={styles.viewTabs}>
          <button className={`${styles.viewTab} ${activeView === 'resources' ? styles.viewTabActive : ''}`} onClick={() => setActiveView('resources')}>
            Resources <span className={styles.count}>{state.resourceCount}</span>
          </button>
          <button className={`${styles.viewTab} ${activeView === 'outputs' ? styles.viewTabActive : ''}`} onClick={() => setActiveView('outputs')}>
            Outputs <span className={styles.count}>{state.outputCount}</span>
          </button>
        </div>
        {activeView === 'resources' && (
          <div className={styles.toolbarRight}>
            <input className={styles.search} type="search" placeholder="Filter resources..." value={searchQuery} onChange={e => setSearchQuery(e.target.value)} />
            <select className={styles.typeFilter} value={filterType} onChange={e => setFilterType(e.target.value)}>
              <option value="">All types</option>
              {resourceTypes.map(t => <option key={t} value={t}>{t}</option>)}
            </select>
            <button className={styles.expandBtn} onClick={expandAll}>Expand all</button>
            <button className={styles.expandBtn} onClick={collapseAll}>Collapse all</button>
          </div>
        )}
      </div>

      {/* Resources view */}
      {activeView === 'resources' && (
        <div className={styles.resourceList}>
          {managedResources.length > 0 && (
            <div className={styles.resourceGroup}>
              <h4 className={styles.groupTitle}>Managed Resources <span className={styles.count}>{managedResources.length}</span></h4>
              {managedResources.map(r => (
                <ResourceRow key={r.address} resource={r} expanded={expandedResources.has(r.address)} onToggle={() => toggleResource(r.address)} />
              ))}
            </div>
          )}
          {dataResources.length > 0 && (
            <div className={styles.resourceGroup}>
              <h4 className={styles.groupTitle}>Data Sources <span className={styles.count}>{dataResources.length}</span></h4>
              {dataResources.map(r => (
                <ResourceRow key={r.address} resource={r} expanded={expandedResources.has(r.address)} onToggle={() => toggleResource(r.address)} />
              ))}
            </div>
          )}
          {filtered.length === 0 && <p className={styles.noResults}>No resources match your filter.</p>}
        </div>
      )}

      {/* Outputs view */}
      {activeView === 'outputs' && (
        <div className={styles.outputList}>
          {Object.keys(outputs).length === 0 ? (
            <p className={styles.noResults}>No outputs defined in this state.</p>
          ) : (
            Object.entries(outputs).map(([key, output]) => (
              <div key={key} className={styles.outputRow}>
                <div className={styles.outputKey}>
                  <code>{key}</code>
                  {output.sensitive && <span className={styles.sensitiveBadge}>🔒 sensitive</span>}
                </div>
                <div className={styles.outputValue}>
                  <code>{typeof output.value === 'object' ? JSON.stringify(output.value, null, 2) : String(output.value)}</code>
                </div>
                <div className={styles.outputType}>{output.type}</div>
              </div>
            ))
          )}
        </div>
      )}
    </div>
  );
};

/** Single resource row with expandable attributes */
const ResourceRow: React.FC<{ resource: StateResource; expanded: boolean; onToggle: () => void }> = ({ resource, expanded, onToggle }) => {
  const attrs = resource.instances[0]?.attributes ?? {};
  const attrCount = Object.keys(attrs).length;
  const id = (attrs.id as string) ?? (attrs.arn as string) ?? '';

  return (
    <div className={styles.resource}>
      <button className={styles.resourceHeader} onClick={onToggle}>
        <span className={styles.expandIcon}>{expanded ? '▾' : '▸'}</span>
        <span className={styles.resourceType}>{resource.type}</span>
        <span className={styles.resourceName}>{resource.name}</span>
        {id && <span className={styles.resourceId}>{id.length > 50 ? id.slice(0, 50) + '...' : id}</span>}
        <span className={styles.attrCount}>{attrCount} attrs</span>
        <span className={styles.providerBadge}>{resource.provider}</span>
      </button>
      {expanded && (
        <div className={styles.attributes}>
          <table className={styles.attrTable}>
            <thead>
              <tr><th>Attribute</th><th>Value</th></tr>
            </thead>
            <tbody>
              {Object.entries(attrs).sort(([a], [b]) => a.localeCompare(b)).map(([key, value]) => (
                <tr key={key}>
                  <td className={styles.attrKey}>{key}</td>
                  <td className={styles.attrValue}>
                    {value === null ? <span className={styles.nullValue}>null</span> :
                     typeof value === 'object' ? <pre className={styles.jsonValue}>{JSON.stringify(value, null, 2)}</pre> :
                     typeof value === 'boolean' ? <span className={value ? styles.trueValue : styles.falseValue}>{String(value)}</span> :
                     <span>{String(value)}</span>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
};

export default StateTab;
