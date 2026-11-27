import React, { useState } from 'react';
import { useParams, useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { getWorkspace, triggerWorkspaceRun, deleteWorkspace, destroyWorkspaceResources, destroyPreview, getDestroyStatus, listVariables, updateWorkspaceTags, getOrgTags, updateWorkspace, parseDowngradeConfirmation, type WorkspaceDetail, type DestroyPreviewResource, type DowngradeConfirmation } from '../api/client';
import { useRuns } from '../hooks/useRuns';
import Tabs from '../components/common/Tabs';
import Button from '../components/common/Button';
import Modal from '../components/common/Modal';
import StatusBadge from '../components/common/StatusBadge';
import SkeletonScreen from '../components/common/SkeletonScreen';
import EnvironmentTierBadge from '../components/workspace/EnvironmentTierBadge';
import EnvironmentTierSelect from '../components/workspace/EnvironmentTierSelect';
import RunsTab from './RunsTab';
import VariablesTab from './VariablesTab';
import StateTab from './StateTab';
import AccessTab from './AccessTab';
import AgentWorkbench from '../components/workspace/agent/AgentWorkbench';
import { IDE } from '../components/workspace/code-editor';
import DriftSettings from '../components/workspace/DriftSettings';
import RunTriggersPanel from '../components/workspace/RunTriggersPanel';
import WorkspaceCostSummary from '../components/workspace/WorkspaceCostSummary';
import type { Workspace, RunDisplayStatus } from '../types';
import type { Run } from '../api/client';
import { useOrgRole } from '../hooks/useOrgRole';
import { useWorkspacePermissions } from '../hooks/useWorkspacePermissions';
import styles from './WorkspaceDetailPage.module.css';

function mapRunStatus(run: Run): RunDisplayStatus {
  const map: Record<string, RunDisplayStatus> = {
    Running: 'Applying',
    Success: 'Applied',
    Failed: 'Errored',
    Cancelled: 'Cancelled',
    Queued: 'Planning',
  };
  return map[run.status] ?? 'Planning';
}

function toWorkspace(ws: WorkspaceDetail): Workspace {
  return {
    id: ws.id,
    name: ws.name,
    environment: ws.environmentName,
    environmentTier: ws.environmentTier ?? 'development',
    resourceCount: 0,
    terraformVersion: 'latest',
    executionMode: 'plan-only',
    tags: [],
    lastUpdated: ws.updatedAt,
    locked: false,
    terraformDirectoryPath: ws.terraformDirectoryPath,
    tfvarsFilePath: ws.tfvarsFilePath,
  };
}

const OverviewTab: React.FC<{ workspace: Workspace; latestRun?: Run; onTriggerRun: () => void; onTriggerRefresh?: () => void; triggerLoading: boolean; canTrigger: boolean }> = ({
  workspace, latestRun, onTriggerRun, onTriggerRefresh, triggerLoading, canTrigger,
}) => (
  <div className={styles.overviewGrid}>
    <div>
      {workspace.locked && (
        <div className={styles.lockIndicator}>
          🔒 Workspace locked{workspace.lockRunId ? ` by run ${workspace.lockRunId}` : ''}
        </div>
      )}
      <div className={styles.summaryCard}>
        <h3 className={styles.summaryTitle}>Latest Run</h3>
        {latestRun ? (
          <>
            <div className={styles.summaryRow}>
              <span className={styles.summaryLabel}>Status</span>
              <StatusBadge status={mapRunStatus(latestRun)} size="sm" />
            </div>
            <div className={styles.summaryRow}>
              <span className={styles.summaryLabel}>Duration</span>
              <span className={styles.summaryValue}>
                {latestRun.durationMs ? `${(latestRun.durationMs / 1000).toFixed(1)}s` : '—'}
              </span>
            </div>
            <div className={styles.summaryRow}>
              <span className={styles.summaryLabel}>Resources</span>
              <span className={styles.summaryValue}>{workspace.resourceCount}</span>
            </div>
          </>
        ) : (
          <p style={{ color: 'var(--text-muted)' }}>No runs yet</p>
        )}
      </div>
      <WorkspaceCostSummary workspaceId={workspace.id} />
      <div className={styles.summaryCard}>
        <h3 className={styles.summaryTitle}>Actions</h3>
        {canTrigger ? (
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
            <Button variant="primary" size="sm" onClick={onTriggerRun} loading={triggerLoading}>
              Plan
            </Button>
            {onTriggerRefresh && (
              <Button variant="secondary" size="sm" onClick={onTriggerRefresh} loading={triggerLoading}>
                Refresh & Plan
              </Button>
            )}
          </div>
        ) : (
          <p style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-xs)' }}>Read-only access</p>
        )}
      </div>
    </div>
    <div className={styles.metaSidebar}>
      <h3 className={styles.summaryTitle}>Metadata</h3>
      <div className={styles.metaRow}>
        <span className={styles.summaryLabel}>Terraform</span>
        <span className={styles.summaryValue}>{workspace.terraformVersion}</span>
      </div>
      <div className={styles.metaRow}>
        <span className={styles.summaryLabel}>Execution Mode</span>
        <span className={styles.summaryValue}>{workspace.executionMode}</span>
      </div>
      {workspace.terraformDirectoryPath && (
        <div className={styles.metaRow}>
          <span className={styles.summaryLabel}>TF Directory</span>
          <span className={styles.summaryValue} style={{ wordBreak: 'break-all' }}>{workspace.terraformDirectoryPath}</span>
        </div>
      )}
      {workspace.tfvarsFilePath && (
        <div className={styles.metaRow}>
          <span className={styles.summaryLabel}>tfvars File</span>
          <span className={styles.summaryValue} style={{ wordBreak: 'break-all' }}>{workspace.tfvarsFilePath}</span>
        </div>
      )}
      <div className={styles.metaRow}>
        <span className={styles.summaryLabel}>Environment</span>
        <span className={styles.summaryValue}>{workspace.environment}</span>
      </div>
      <div className={styles.metaRow}>
        <span className={styles.summaryLabel}>VCS</span>
        <span className={styles.summaryValue}>{workspace.vcsRepo ?? 'Not connected'}</span>
      </div>
      {workspace.tags.length > 0 && (
        <div style={{ marginTop: 'var(--space-3)' }}>
          <span className={styles.summaryLabel}>Tags</span>
          <div className={styles.tags}>
            {workspace.tags.map((t) => (
              <span key={t} className={styles.tag}>{t}</span>
            ))}
          </div>
        </div>
      )}
    </div>
  </div>
);

const PlaceholderTab: React.FC<{ label: string }> = ({ label }) => (
  <div className={styles.placeholder}>{label} — coming soon</div>
);

const SettingsTab: React.FC<{ workspaceId: string; workspaceName: string; canDestroy?: boolean; environmentTier: string }> = ({ workspaceId, workspaceName, canDestroy = true, environmentTier }) => {
  const navigate = useNavigate();
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const queryClient = useQueryClient();
  const [confirmName, setConfirmName] = useState('');
  const [deleting, setDeleting] = useState(false);
  const [showDelete, setShowDelete] = useState(false);
  const [destroying, setDestroying] = useState(false);
  const [destroyMsg, setDestroyMsg] = useState<string | null>(null);
  const [showDestroyPreview, setShowDestroyPreview] = useState(false);
  const [previewLoading, setPreviewLoading] = useState(false);
  const [previewResources, setPreviewResources] = useState<DestroyPreviewResource[]>([]);
  const [previewMessage, setPreviewMessage] = useState('');
  const [tags, setTags] = useState<string[]>([]);
  const [tagInput, setTagInput] = useState('');
  const [tagSuggestions, setTagSuggestions] = useState<string[]>([]);
  const { isAdmin } = useOrgRole();

  // Environment tier editing (Requirements 6.2, 6.6)
  const [tier, setTier] = useState(environmentTier);
  const [savingTier, setSavingTier] = useState(false);
  const [tierMsg, setTierMsg] = useState<string | null>(null);
  const [downgrade, setDowngrade] = useState<DowngradeConfirmation | null>(null);

  React.useEffect(() => { setTier(environmentTier); }, [environmentTier]);

  const persistTier = async (confirm: boolean) => {
    setSavingTier(true); setTierMsg(null);
    try {
      await updateWorkspace(workspaceId, { environmentTier: tier }, confirm);
      setDowngrade(null);
      setTierMsg('Environment tier updated.');
      queryClient.invalidateQueries({ queryKey: ['workspace', workspaceId] });
      queryClient.invalidateQueries({ queryKey: ['workspaces'] });
    } catch (err) {
      const dc = parseDowngradeConfirmation(err);
      if (dc && !confirm) {
        // Production → lower tier needs explicit confirmation (Requirement 6.6)
        setDowngrade(dc);
      } else {
        setTierMsg(`Failed: ${err instanceof Error ? err.message : 'Unknown error'}`);
      }
    } finally {
      setSavingTier(false);
    }
  };

  // Fetch workspace tags on mount
  React.useEffect(() => {
    (async () => {
      try {
        const ws = await getWorkspace(workspaceId);
        if ((ws as any).tags) setTags((ws as any).tags);
      } catch {}
    })();
  }, [workspaceId]);

  // Fetch autocomplete suggestions when typing
  React.useEffect(() => {
    if (!tagInput.trim()) { setTagSuggestions([]); return; }
    const timer = setTimeout(async () => {
      try {
        const suggestions = await getOrgTags(tagInput);
        setTagSuggestions(suggestions.filter(s => !tags.includes(s)));
      } catch { setTagSuggestions([]); }
    }, 200);
    return () => clearTimeout(timer);
  }, [tagInput, tags]);

  const handleAddTag = async (tag: string) => {
    const t = tag.trim().toLowerCase();
    if (!t || tags.includes(t)) return;
    const newTags = [...tags, t];
    setTags(newTags);
    setTagInput('');
    setTagSuggestions([]);
    try { await updateWorkspaceTags(workspaceId, newTags); } catch { setTags(tags); }
  };

  const handleRemoveTag = async (tag: string) => {
    const newTags = tags.filter(t => t !== tag);
    setTags(newTags);
    try { await updateWorkspaceTags(workspaceId, newTags); } catch { setTags(tags); }
  };

  const [destroyOutput, setDestroyOutput] = useState('');
  const [destroyElapsed, setDestroyElapsed] = useState(0);

  // Poll destroy status when destroying
  React.useEffect(() => {
    if (!destroying) return;
    const poll = async () => {
      try {
        const s = await getDestroyStatus(workspaceId);
        setDestroyOutput(s.output);
        if (s.status === 'success') { setDestroying(false); setDestroyMsg('All resources destroyed successfully.'); setShowDestroyPreview(false); }
        else if (s.status === 'failed') { setDestroying(false); setDestroyMsg(`Destroy failed: ${s.error ?? 'Unknown error'}`); }
      } catch { }
    };
    poll();
    const interval = setInterval(poll, 2000);
    return () => clearInterval(interval);
  }, [destroying, workspaceId]);

  React.useEffect(() => {
    if (!destroying) { setDestroyElapsed(0); return; }
    const t = setInterval(() => setDestroyElapsed(e => e + 1), 1000);
    return () => clearInterval(t);
  }, [destroying]);

  const handleDestroyPreview = async () => {
    setPreviewLoading(true); setDestroyMsg(null);
    try {
      const result = await destroyPreview(workspaceId);
      setPreviewResources(result.resources);
      setPreviewMessage(result.message);
      setShowDestroyPreview(true);
    } catch (err: any) {
      setDestroyMsg(`Failed: ${err?.message ?? 'Unknown error'}`);
    }
    setPreviewLoading(false);
  };

  const handleDestroy = async () => {
    setDestroying(true); setDestroyMsg(null); setDestroyOutput('');
    try {
      await destroyWorkspaceResources(workspaceId);
      // Don't set destroying=false here — the polling effect will detect completion
    } catch (err: any) {
      setDestroyMsg(`Failed: ${err?.message ?? 'Unknown error'}`);
      setDestroying(false);
    }
  };

  const handleDelete = async () => {
    if (confirmName !== workspaceName) return;
    setDeleting(true);
    try {
      await deleteWorkspace(workspaceId);
      navigate(`/app/${orgSlug || 'local'}/workspaces`);
    } catch (err: any) {
      alert(`Failed to delete: ${err?.message ?? 'Unknown error'}`);
    }
    setDeleting(false);
  };

  return (
    <div style={{ padding: 'var(--space-4) 0' }}>
      {/* Environment Tier Section (Requirements 6.2, 6.3, 6.6) */}
      <div style={{ marginBottom: 'var(--space-6)', background: 'var(--surface-bg)', borderRadius: 'var(--radius-lg)', padding: 'var(--space-4)', boxShadow: 'var(--shadow-ring)' }}>
        <h3 style={{ fontSize: 'var(--font-size-sm)', fontWeight: 'var(--font-weight-semibold)', color: 'var(--text-secondary)', textTransform: 'uppercase', letterSpacing: '0.05em', margin: '0 0 var(--space-3) 0' }}>Environment Tier</h3>
        <div style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-3)', marginBottom: 'var(--space-2)' }}>
          <span style={{ fontSize: 'var(--font-size-sm)', color: 'var(--text-muted)' }}>Current:</span>
          <EnvironmentTierBadge tier={environmentTier} />
        </div>
        {isAdmin ? (
          <>
            <div style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-2)', flexWrap: 'wrap' }}>
              <EnvironmentTierSelect value={tier} onChange={setTier} disabled={savingTier} aria-label="Environment tier" />
              <Button variant="primary" size="sm" onClick={() => persistTier(false)} loading={savingTier} disabled={tier === environmentTier || savingTier}>
                Save
              </Button>
            </div>
            {tierMsg && (
              <p style={{ margin: 'var(--space-2) 0 0 0', fontSize: 'var(--font-size-xs)', color: tierMsg.startsWith('Failed') ? 'var(--color-error)' : 'var(--color-success)' }}>{tierMsg}</p>
            )}
          </>
        ) : (
          <p style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-xs)', margin: 0 }}>Only admins can change the environment tier.</p>
        )}
      </div>

      {/* Downgrade confirmation dialog (Requirement 6.6) */}
      <Modal open={!!downgrade} onClose={() => setDowngrade(null)} title="Confirm environment downgrade">
        <div>
          <p style={{ fontSize: 'var(--font-size-sm)', color: 'var(--text-secondary)', marginTop: 0 }}>
            {downgrade?.message ?? `Changing this workspace from 'production' to '${downgrade?.targetTier}' reduces protections such as approval gates and longer lock timeouts.`}
          </p>
          <div style={{ display: 'flex', gap: 'var(--space-2)', justifyContent: 'flex-end', marginTop: 'var(--space-4)' }}>
            <Button variant="secondary" size="sm" onClick={() => setDowngrade(null)}>Cancel</Button>
            <Button variant="danger" size="sm" onClick={() => persistTier(true)} loading={savingTier}>Downgrade anyway</Button>
          </div>
        </div>
      </Modal>

      {/* Tags Section */}
      <div style={{ marginBottom: 'var(--space-6)', background: 'var(--surface-bg)', borderRadius: 'var(--radius-lg)', padding: 'var(--space-4)', boxShadow: 'var(--shadow-ring)' }}>
        <h3 style={{ fontSize: 'var(--font-size-sm)', fontWeight: 'var(--font-weight-semibold)', color: 'var(--text-secondary)', textTransform: 'uppercase', letterSpacing: '0.05em', margin: '0 0 var(--space-3) 0' }}>Tags</h3>
        <div style={{ display: 'flex', flexWrap: 'wrap', gap: 'var(--space-2)', marginBottom: 'var(--space-3)' }}>
          {tags.length === 0 && <span style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-sm)' }}>No tags</span>}
          {tags.map(tag => (
            <span key={tag} style={{ display: 'inline-flex', alignItems: 'center', gap: 'var(--space-1)', fontSize: 'var(--font-size-xs)', padding: '2px var(--space-2)', borderRadius: 'var(--radius-full)', background: 'var(--frosted)', color: 'var(--text-secondary)', border: '1px solid var(--border-color)' }}>
              {tag}
              {isAdmin && (
                <button onClick={() => handleRemoveTag(tag)} style={{ background: 'none', border: 'none', color: 'var(--text-muted)', cursor: 'pointer', padding: 0, fontSize: 'var(--font-size-xs)', lineHeight: 1 }} aria-label={`Remove tag ${tag}`}>✕</button>
              )}
            </span>
          ))}
        </div>
        {isAdmin && (
          <div style={{ position: 'relative' }}>
            <input
              type="text"
              value={tagInput}
              onChange={e => setTagInput(e.target.value)}
              onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); handleAddTag(tagInput); } }}
              placeholder="Add a tag…"
              style={{ width: '100%', maxWidth: 300, padding: 'var(--space-2) var(--space-3)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-md)', fontSize: 'var(--font-size-sm)', fontFamily: 'inherit', background: 'var(--frosted)', color: 'var(--text-primary)' }}
              aria-label="Add tag"
            />
            {tagSuggestions.length > 0 && (
              <div style={{ position: 'absolute', top: '100%', left: 0, width: 300, background: 'var(--surface-bg)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-md)', marginTop: 4, zIndex: 10, maxHeight: 160, overflowY: 'auto' }}>
                {tagSuggestions.map(s => (
                  <button key={s} onClick={() => handleAddTag(s)} style={{ display: 'block', width: '100%', textAlign: 'left', padding: 'var(--space-2) var(--space-3)', border: 'none', background: 'transparent', color: 'var(--text-primary)', cursor: 'pointer', fontSize: 'var(--font-size-sm)', fontFamily: 'inherit' }}
                    onMouseEnter={e => (e.currentTarget.style.background = 'var(--frosted)')}
                    onMouseLeave={e => (e.currentTarget.style.background = 'transparent')}
                  >{s}</button>
                ))}
              </div>
            )}
          </div>
        )}
        {!isAdmin && <p style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-xs)', margin: 0 }}>Only admins can manage tags.</p>}
      </div>

      <RunTriggersPanel workspaceId={workspaceId} />

      <DriftSettings workspaceId={workspaceId} />

      <div className={styles.dangerZone}>
        <h3 className={styles.dangerTitle}>Danger Zone</h3>
        {canDestroy && (
        <div className={styles.dangerRow}>
          <div>
            <strong>Destroy resources</strong>
            <p className={styles.dangerDesc}>Preview and destroy all AWS resources managed by this workspace.</p>
          </div>
          {!destroying && <button className={styles.dangerBtn} onClick={handleDestroyPreview} disabled={previewLoading}>
            {previewLoading ? 'Scanning...' : 'Preview Destroy'}
          </button>}
        </div>
        )}

        {/* Destroy Preview */}
        {canDestroy && showDestroyPreview && !destroying && (
          <div style={{ padding: 'var(--space-3) var(--space-4)', borderTop: '1px solid rgba(229,72,77,0.2)' }}>
            <div style={{ fontSize: 'var(--font-size-sm)', fontWeight: 600, color: 'var(--color-error)', marginBottom: 'var(--space-2)' }}>
              {previewMessage}
            </div>
            {previewResources.length > 0 && (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 4, marginBottom: 'var(--space-3)' }}>
                {previewResources.map((r, i) => (
                  <div key={i} style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-3)', padding: 'var(--space-2) var(--space-3)', background: 'rgba(229,72,77,0.04)', borderRadius: 'var(--radius-sm)', fontSize: 'var(--font-size-xs)' }}>
                    <span style={{ color: 'var(--color-error)', fontWeight: 700, minWidth: 16 }}>−</span>
                    <span style={{ fontFamily: 'var(--font-mono)', color: 'var(--text-primary)', flex: 1 }}>{r.address}</span>
                    <span style={{ color: 'var(--text-muted)', fontSize: 10 }}>{r.provider}</span>
                  </div>
                ))}
              </div>
            )}
            <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end' }}>
              <button onClick={() => setShowDestroyPreview(false)} style={{ padding: '6px 14px', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-md)', background: 'none', color: 'var(--text-secondary)', fontSize: '12px', cursor: 'pointer', fontFamily: 'var(--font-family)' }}>Cancel</button>
              <button onClick={handleDestroy} disabled={previewResources.length === 0} style={{ padding: '6px 14px', border: 'none', borderRadius: 'var(--radius-md)', background: 'var(--color-error)', color: '#fff', fontSize: '12px', fontWeight: 600, cursor: 'pointer', fontFamily: 'var(--font-family)' }}>
                Destroy {previewResources.length} Resource{previewResources.length !== 1 ? 's' : ''}
              </button>
            </div>
          </div>
        )}

        {/* Live Destroy Progress */}
        {canDestroy && destroying && (
          <div style={{ padding: 'var(--space-4)', borderTop: '1px solid rgba(229,72,77,0.2)' }}>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: 'var(--space-3)' }}>
              <div style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
                <div style={{ width: 14, height: 14, border: '2px solid rgba(229,72,77,0.3)', borderTopColor: 'var(--color-error)', borderRadius: '50%', animation: 'spin 0.8s linear infinite' }} />
                <span style={{ fontSize: 14, fontWeight: 600, color: 'var(--color-error)' }}>Destroying resources...</span>
              </div>
              <span style={{ fontSize: 11, color: 'var(--text-muted)', fontVariantNumeric: 'tabular-nums' }}>{Math.floor(destroyElapsed / 60)}m {destroyElapsed % 60}s</span>
            </div>

            {/* Per-resource status cards */}
            <div style={{ display: 'flex', flexDirection: 'column', gap: 3, marginBottom: 'var(--space-3)' }}>
              {previewResources.map((r, i) => {
                const addr = r.address;
                const isDestroyed = destroyOutput.includes(`${addr}: Destruction complete`) || destroyOutput.includes(`Destroy complete after`);
                const isDestroying = destroyOutput.includes(`${addr}: Destroying...`) && !isDestroyed;
                const resourceStatus = isDestroyed ? 'destroyed' : isDestroying ? 'destroying' : 'pending';
                return (
                  <div key={i} style={{
                    display: 'flex', alignItems: 'center', gap: 10, padding: '8px 12px',
                    borderRadius: 6,
                    background: resourceStatus === 'destroyed' ? 'rgba(34,197,94,0.06)' : resourceStatus === 'destroying' ? 'rgba(245,158,11,0.06)' : 'rgba(255,255,255,0.02)',
                    border: `1px solid ${resourceStatus === 'destroyed' ? 'rgba(34,197,94,0.15)' : resourceStatus === 'destroying' ? 'rgba(245,158,11,0.15)' : 'rgba(255,255,255,0.04)'}`,
                    transition: 'all 0.3s ease',
                  }}>
                    {resourceStatus === 'destroyed' && <span style={{ color: 'var(--color-success)', fontWeight: 700, fontSize: 14 }}>✓</span>}
                    {resourceStatus === 'destroying' && <div style={{ width: 12, height: 12, border: '2px solid rgba(245,158,11,0.3)', borderTopColor: '#f59e0b', borderRadius: '50%', animation: 'spin 0.8s linear infinite', flexShrink: 0 }} />}
                    {resourceStatus === 'pending' && <span style={{ color: 'var(--text-muted)', fontSize: 12, width: 14, textAlign: 'center' }}>○</span>}
                    <span style={{
                      fontFamily: 'var(--font-mono)', fontSize: 12, flex: 1,
                      color: resourceStatus === 'destroyed' ? 'var(--color-success)' : resourceStatus === 'destroying' ? '#f59e0b' : 'var(--text-muted)',
                      textDecoration: resourceStatus === 'destroyed' ? 'line-through' : 'none',
                      opacity: resourceStatus === 'destroyed' ? 0.6 : 1,
                    }}>{addr}</span>
                    <span style={{ fontSize: 10, color: 'var(--text-muted)' }}>{r.provider}</span>
                    <span style={{
                      fontSize: 9, fontWeight: 600, padding: '1px 6px', borderRadius: 4,
                      background: resourceStatus === 'destroyed' ? 'rgba(34,197,94,0.1)' : resourceStatus === 'destroying' ? 'rgba(245,158,11,0.1)' : 'rgba(255,255,255,0.04)',
                      color: resourceStatus === 'destroyed' ? 'var(--color-success)' : resourceStatus === 'destroying' ? '#f59e0b' : 'var(--text-muted)',
                    }}>
                      {resourceStatus === 'destroyed' ? 'DESTROYED' : resourceStatus === 'destroying' ? 'DESTROYING' : 'PENDING'}
                    </span>
                  </div>
                );
              })}
            </div>

            {/* Progress bar */}
            {previewResources.length > 0 && (() => {
              const destroyed = previewResources.filter(r => destroyOutput.includes(`${r.address}: Destruction complete`)).length;
              const pct = Math.round((destroyed / previewResources.length) * 100);
              return (
                <div style={{ marginBottom: 'var(--space-3)' }}>
                  <div style={{ display: 'flex', justifyContent: 'space-between', fontSize: 11, color: 'var(--text-muted)', marginBottom: 4 }}>
                    <span>{destroyed} of {previewResources.length} destroyed</span>
                    <span>{pct}%</span>
                  </div>
                  <div style={{ height: 4, background: 'rgba(255,255,255,0.06)', borderRadius: 2, overflow: 'hidden' }}>
                    <div style={{ height: '100%', width: `${pct}%`, background: 'var(--color-error)', borderRadius: 2, transition: 'width 0.5s ease' }} />
                  </div>
                </div>
              );
            })()}
          </div>
        )}

        {canDestroy && destroyMsg && !destroying && <div style={{ padding: 'var(--space-2) var(--space-4)', fontSize: 'var(--font-size-xs)', color: destroyMsg.startsWith('Failed') || destroyMsg.startsWith('Destroy failed') ? 'var(--color-error)' : 'var(--color-success)' }}>{destroyMsg}</div>}
        {!showDelete ? (
          <div className={styles.dangerRow}>
            <div>
              <strong>Delete this workspace</strong>
              <p className={styles.dangerDesc}>Once deleted, all runs, variables, and VCS connections for this workspace will be permanently removed.</p>
            </div>
            <button className={styles.dangerBtn} onClick={() => setShowDelete(true)}>Delete Workspace</button>
          </div>
        ) : (
          <div className={styles.deleteConfirm}>
            <p className={styles.deleteWarning}>⚠ This action cannot be undone. This will permanently delete the workspace, all associated runs, variables, and VCS connections.</p>
            <p className={styles.deletePrompt}>Please type <strong>{workspaceName}</strong> to confirm:</p>
            <input className={styles.deleteInput} value={confirmName} onChange={e => setConfirmName(e.target.value)} placeholder={workspaceName} autoFocus />
            <div className={styles.deleteActions}>
              <button className={styles.cancelDeleteBtn} onClick={() => { setShowDelete(false); setConfirmName(''); }}>Cancel</button>
              <button className={styles.confirmDeleteBtn} onClick={handleDelete} disabled={confirmName !== workspaceName || deleting}>
                {deleting ? 'Deleting...' : 'I understand, delete this workspace'}
              </button>
            </div>
          </div>
        )}
      </div>
    </div>
  );
};

const AWS_REQUIRED_KEYS = ['AWS_ACCESS_KEY_ID', 'AWS_SECRET_ACCESS_KEY'];

const WorkspaceDetailPage: React.FC = () => {
  const { id, orgSlug } = useParams<{ id: string; orgSlug: string }>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { isAdmin } = useOrgRole();
  const { permissions, isLoading: permsLoading } = useWorkspacePermissions(id);

  // While permissions are loading, admins get full access; once loaded, use actual permissions
  const canPlan = permissions ? !!permissions.canPlan : true;
  const canManageVariables = permissions ? !!permissions.canManageVariables : true;
  const canManageSettings = permissions ? !!permissions.canManageSettings : true;
  const canDestroy = permissions ? !!permissions.canDestroy : true;
  const canApply = permissions ? !!permissions.canApply : isAdmin;
  const { data: wsDetail, isLoading } = useQuery({
    queryKey: ['workspace', id],
    queryFn: () => getWorkspace(id!),
    enabled: !!id,
  });
  const { data: runs } = useRuns(wsDetail ? { environment: wsDetail.environmentName } : undefined);
  const [activeTab, setActiveTab] = useState('overview');
  const [triggerLoading, setTriggerLoading] = useState(false);
  const [awsCredsWarning, setAwsCredsWarning] = useState(false);

  const handleTriggerRun = async () => {
    if (!id) return;

    // Always fetch fresh variables before checking — don't rely on stale cache
    try {
      const freshVars = await listVariables(id);
      // Update the query cache so VariablesTab also sees fresh data
      queryClient.setQueryData(['workspace-variables', id], freshVars);
      const keys = freshVars.map(v => v.key.toUpperCase());
      const hasCreds = AWS_REQUIRED_KEYS.every(k => keys.includes(k));

      if (!hasCreds) {
        setAwsCredsWarning(true);
        setActiveTab('variables');
        return;
      }
    } catch {
      // If we can't fetch variables, let the run attempt proceed — backend will catch it
    }

    setAwsCredsWarning(false);
    setTriggerLoading(true);
    try {
      const result = await triggerWorkspaceRun(id);
      if (result?.runId) {
        navigate(`/app/${orgSlug || 'local'}/workspaces/${id}/runs/${result.runId}`);
      }
    } catch (err: any) {
      alert(`Failed to trigger run: ${err?.message ?? 'Unknown error'}`);
    } finally {
      setTriggerLoading(false);
    }
  };

  const handleTriggerRefresh = async () => {
    if (!id) return;
    setTriggerLoading(true);
    try {
      const result = await triggerWorkspaceRun(id, true);
      if (result?.runId) {
        navigate(`/app/${orgSlug || 'local'}/workspaces/${id}/runs/${result.runId}`);
      }
    } catch (err: any) {
      alert(`Failed to trigger run: ${err?.message ?? 'Unknown error'}`);
    } finally {
      setTriggerLoading(false);
    }
  };

  if (isLoading) return <SkeletonScreen variant="workspace-list" />;

  if (!wsDetail) {
    return (
      <div className={styles.placeholder}>
        Workspace not found. <button onClick={() => navigate(`/app/${orgSlug || 'local'}/workspaces`)}>Back to Workspaces</button>
      </div>
    );
  }

  const workspace = toWorkspace(wsDetail);
  const latestRun = runs?.[0];

  const variablesContent = (
    <>
      {awsCredsWarning && (
        <div className={styles.awsWarning}>
          <span className={styles.awsWarningIcon}>⚠</span>
          <div>
            <strong>AWS credentials required</strong>
            <p>Add <code>AWS_ACCESS_KEY_ID</code> and <code>AWS_SECRET_ACCESS_KEY</code> as environment variables before running a plan. You can use the AWS Quick Setup or add them manually.</p>
          </div>
          <button className={styles.awsWarningDismiss} onClick={() => setAwsCredsWarning(false)}>✕</button>
        </div>
      )}
      <VariablesTab workspaceId={id!} />
    </>
  );

  const tabs = [
    { id: 'overview', label: 'Overview', content: <OverviewTab workspace={workspace} latestRun={latestRun} onTriggerRun={handleTriggerRun} onTriggerRefresh={handleTriggerRefresh} triggerLoading={triggerLoading} canTrigger={canPlan} /> },
    { id: 'runs', label: 'Runs', content: <RunsTab workspaceId={workspace.id} environmentName={workspace.environment} /> },
    { id: 'state', label: 'State', content: <StateTab workspaceId={id!} /> },
    ...(canManageVariables ? [{ id: 'variables', label: 'Variables', content: variablesContent }] : []),
    ...(canManageSettings ? [{ id: 'settings', label: 'Settings', content: <SettingsTab workspaceId={id!} workspaceName={workspace.name} canDestroy={canDestroy} environmentTier={workspace.environmentTier} /> }] : []),
    ...(isAdmin ? [{ id: 'access', label: 'Access', content: <AccessTab workspaceId={id!} orgId={sessionStorage.getItem('selected_org') ?? ''} /> }] : []),
    { id: 'agent', label: '🤖 Agent', content: <AgentWorkbench workspaceId={id!} workspaceName={workspace.name} /> },
    { id: 'code', label: '⚡ Code', content: <div style={{ height: 'calc(100vh - 200px)', minHeight: 500 }}><IDE workspaceId={id!} workspaceName={workspace.name} /></div> },
  ];

  return (
    <div className={styles.page}>
      <div className={styles.wsHeader}>
        <div style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-3)', flexWrap: 'wrap' }}>
          <h1 className={styles.wsName}>{workspace.name}</h1>
          <EnvironmentTierBadge tier={workspace.environmentTier} />
        </div>
        <p className={styles.wsDesc}>{workspace.environment} environment</p>
      </div>
      <Tabs tabs={tabs} activeTab={activeTab} onTabChange={setActiveTab} />
    </div>
  );
};

export default WorkspaceDetailPage;

