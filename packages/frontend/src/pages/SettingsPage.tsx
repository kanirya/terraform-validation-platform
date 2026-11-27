import React, { useState, useEffect } from 'react';
import { listVcsProviders, createVcsProvider, updateVcsProvider, testVcsProvider, deleteVcsProvider, getFeatureFlags, updateFeatureFlags, type VcsProviderDto, type FeatureFlags } from '../api/client';
import Button from '../components/common/Button';
import Modal from '../components/common/Modal';
import AiKeyManager from '../components/common/AiKeyManager';
import { useOrgRole } from '../hooks/useOrgRole';
import WebhooksSection from '../components/workspace/WebhooksSection';
import NotificationPreferencesSection from '../components/common/NotificationPreferencesSection';
import styles from './SettingsPage.module.css';

const SettingsPage: React.FC = () => {
  const [providers, setProviders] = useState<VcsProviderDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [showAdd, setShowAdd] = useState(false);
  const [editId, setEditId] = useState<string | null>(null);
  const [formName, setFormName] = useState('');
  const [formProvider, setFormProvider] = useState<'github' | 'azuredevops'>('github');
  const [flags, setFlags] = useState<FeatureFlags | null>(null);
  const [formPat, setFormPat] = useState('');
  const [formOrg, setFormOrg] = useState('');
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);
  const { isAdmin } = useOrgRole();

  const fetchProviders = async () => { setLoading(true); try { setProviders(await listVcsProviders()); } catch { } setLoading(false); };
  useEffect(() => { fetchProviders(); getFeatureFlags().then(setFlags).catch(() => {}); }, []);

  const toggleFlag = async (key: keyof FeatureFlags) => {
    if (!flags) return;
    const updated = await updateFeatureFlags({ [key]: !flags[key] });
    setFlags(updated);
  };

  const resetForm = () => { setFormName(''); setFormProvider('github'); setFormPat(''); setFormOrg(''); setFormError(null); setEditId(null); setShowAdd(false); };

  const handleSave = async () => {
    if (!formName.trim() || !formPat.trim()) { setFormError('Name and PAT are required'); return; }
    if (formProvider === 'azuredevops' && !formOrg.trim()) { setFormError('Organization is required for Azure DevOps'); return; }
    setSaving(true); setFormError(null);
    try {
      if (editId) await updateVcsProvider(editId, { name: formName, personalAccessToken: formPat, organizationName: formProvider === 'azuredevops' ? formOrg : undefined });
      else await createVcsProvider({ name: formName, provider: formProvider, personalAccessToken: formPat, organizationName: formProvider === 'azuredevops' ? formOrg : undefined });
      resetForm(); await fetchProviders();
    } catch (err: any) { setFormError(err?.message ?? 'Failed to save'); }
    setSaving(false);
  };

  const openEdit = (p: VcsProviderDto) => { setEditId(p.id); setFormName(p.name); setFormProvider(p.provider as any); setFormOrg(p.organizationName ?? ''); setFormPat(''); setShowAdd(true); };

  return (
    <div className={styles.page}>
      <h1 className={styles.title}>Settings</h1>

      <div className={styles.section}>
        <h2 className={styles.sectionTitle}>VCS Providers</h2>
        <p className={styles.sectionDesc}>Connect GitHub or Azure DevOps for repository-based workspaces.</p>

        {loading ? <div className={styles.loading}>Loading...</div> : providers.length === 0 ? (
          <div className={styles.empty}>No VCS providers configured yet.</div>
        ) : (
          <div className={styles.providerList}>
            {providers.map(p => (
              <div key={p.id} className={styles.providerCard}>
                <div className={styles.providerInfo}>
                  <span className={styles.providerIcon}>{p.provider === 'github' ? '🐙' : '🔷'}</span>
                  <div>
                    <div className={styles.providerName}>{p.name}</div>
                    <div className={styles.providerMeta}>
                      {p.provider === 'github' ? 'GitHub' : 'Azure DevOps'}
                      {p.gitHubUsername && ` · @${p.gitHubUsername}`}
                      {p.organizationName && ` · ${p.organizationName}`}
                    </div>
                  </div>
                </div>
                <div className={styles.providerStatus}>
                  <span className={`${styles.statusDot} ${p.isConnected ? styles.statusOk : styles.statusFail}`} />
                  {p.isConnected ? 'Connected' : 'Error'}
                  {p.lastError && <span className={styles.providerError} title={p.lastError}>⚠</span>}
                </div>
                <div className={styles.providerActions}>
                  <button className={styles.actionBtn} onClick={() => testVcsProvider(p.id).then(fetchProviders)}>Test</button>
                  <button className={styles.actionBtn} onClick={() => openEdit(p)}>Edit</button>
                  <button className={styles.actionBtn} onClick={() => { if (confirm('Delete?')) deleteVcsProvider(p.id).then(fetchProviders); }}>Delete</button>
                </div>
              </div>
            ))}
          </div>
        )}
        <button className={styles.addBtn} onClick={() => setShowAdd(true)}>+ Add VCS Provider</button>
      </div>

      <Modal open={showAdd} onClose={resetForm} title={editId ? 'Edit Provider' : 'Add VCS Provider'}>
        {/* modal content stays the same */}
        <div className={styles.form}>
          <div className={styles.formGroup}>
            <label>Name</label>
            <input className={styles.input} value={formName} onChange={e => setFormName(e.target.value)} placeholder="My GitHub" />
          </div>
          {!editId && (
            <div className={styles.formGroup}>
              <label>Provider</label>
              <div className={styles.providerToggle}>
                <button className={`${styles.togBtn} ${formProvider === 'github' ? styles.togActive : ''}`} onClick={() => setFormProvider('github')}>GitHub</button>
                <button className={`${styles.togBtn} ${formProvider === 'azuredevops' ? styles.togActive : ''}`} onClick={() => setFormProvider('azuredevops')}>Azure DevOps</button>
              </div>
            </div>
          )}
          {formProvider === 'azuredevops' && (
            <div className={styles.formGroup}>
              <label>Organization</label>
              <input className={styles.input} value={formOrg} onChange={e => setFormOrg(e.target.value)} placeholder="myorg" />
            </div>
          )}
          <div className={styles.formGroup}>
            <label>Personal Access Token</label>
            <input className={styles.input} type="password" value={formPat} onChange={e => setFormPat(e.target.value)} placeholder={editId ? 'New PAT to update' : 'ghp_...'} autoComplete="off" />
            <span className={styles.hint}>{formProvider === 'github' ? 'Settings → Developer settings → Tokens (Classic) → repo scope' : 'User Settings → Personal access tokens → Code (Read)'}</span>
          </div>
          {formError && <div className={styles.formError}>⚠ {formError}</div>}
          <div className={styles.formActions}>
            <Button variant="secondary" size="sm" onClick={resetForm}>Cancel</Button>
            <Button variant="primary" size="sm" onClick={handleSave} loading={saving}>{editId ? 'Update' : 'Add Provider'}</Button>
          </div>
        </div>
      </Modal>

      <div className={styles.grid}>
        <div>
          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>Feature Flags</h2>
            {flags && (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
                {([
                  { key: 'enableWorkspaceLocking' as const, label: 'Workspace Locking', desc: 'Lock workspaces during plan/apply to prevent concurrent runs' },
                  { key: 'enablePolicyChecks' as const, label: 'Policy Checks', desc: 'Evaluate policy sets during the run pipeline' },
                  { key: 'enableCostAnalysis' as const, label: 'Cost Analysis', desc: 'Estimate infrastructure costs during plan analysis' },
                  { key: 'enableStateRefresh' as const, label: 'State Refresh', desc: 'Show option to refresh state from live AWS before planning (detects drift)' },
                ]).map(f => (
                  <div key={f.key} style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', padding: '8px 0', borderBottom: '1px solid rgba(255,255,255,0.04)' }}>
                    <div>
                      <div style={{ fontSize: 13, fontWeight: 500, color: 'var(--text-primary)' }}>{f.label}</div>
                      <div style={{ fontSize: 11, color: 'rgba(255,255,255,0.35)' }}>{f.desc}</div>
                    </div>
                    <button onClick={() => toggleFlag(f.key)} style={{
                      width: 40, height: 22, borderRadius: 11, border: 'none', cursor: 'pointer', position: 'relative', transition: 'background 0.2s',
                      background: flags[f.key] ? '#22c55e' : 'rgba(255,255,255,0.1)',
                    }}>
                      <div style={{
                        width: 16, height: 16, borderRadius: '50%', background: '#fff', position: 'absolute', top: 3, transition: 'left 0.2s',
                        left: flags[f.key] ? 21 : 3,
                      }} />
                    </button>
                  </div>
                ))}
              </div>
            )}
          </div>

          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>Webhooks</h2>
            <WebhooksSection />
          </div>
        </div>
        <div>
          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>🤖 Company AI key</h2>
            <p className={styles.sectionDesc}>
              The infrastructure agent uses this company's key for all of its workspaces, before any server-wide key.
              Keys are validated with the provider when saved, stored encrypted and never shown again.
              Only organization admins can save, replace or remove them.
            </p>
            <AiKeyManager scope="organization" editable={isAdmin} />
          </div>

          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>Notifications</h2>
            <NotificationPreferencesSection />
          </div>
        </div>
      </div>
    </div>
  );
};

export default SettingsPage;
