import React, { useState, useEffect } from 'react';
import { listVcsProviders, createVcsProvider, updateVcsProvider, testVcsProvider, deleteVcsProvider, getFeatureFlags, updateFeatureFlags, getAiConfig, updateAiConfig, type VcsProviderDto, type FeatureFlags } from '../api/client';
import Button from '../components/common/Button';
import Modal from '../components/common/Modal';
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
  const [aiConfig, setAiConfig] = useState<any>(null);
  const [aiSaving, setAiSaving] = useState(false);
  const [aiSuccess, setAiSuccess] = useState(false);

  const fetchProviders = async () => { setLoading(true); try { setProviders(await listVcsProviders()); } catch { } setLoading(false); };
  useEffect(() => { fetchProviders(); getFeatureFlags().then(setFlags).catch(() => {}); getAiConfig().then(setAiConfig).catch(() => {}); }, []);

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
            <h2 className={styles.sectionTitle}>🤖 AI / LLM Configuration</h2>
            <p className={styles.sectionDesc}>Configure AI provider and API keys for code suggestions, plan reviews, and infrastructure analysis.</p>
            {aiConfig && (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
                {/* Provider selection */}
                <div style={{ display: 'flex', gap: 8 }}>
                  {['openai', 'anthropic'].map(p => (
                    <button key={p} onClick={() => setAiConfig({ ...aiConfig, provider: p })} style={{
                      padding: '8px 16px', borderRadius: 8, border: `1px solid ${aiConfig.provider === p ? 'var(--accent)' : 'rgba(255,255,255,0.08)'}`,
                      background: aiConfig.provider === p ? 'rgba(0,153,255,0.08)' : 'none', color: aiConfig.provider === p ? 'var(--accent)' : 'var(--text-secondary)',
                      cursor: 'pointer', fontSize: 13, fontWeight: 500, fontFamily: 'var(--font-family)',
                    }}>
                      {p === 'openai' ? '🟢 OpenAI' : '🟣 Anthropic'}
                    </button>
                  ))}
                </div>

                {/* OpenAI settings */}
                {aiConfig.provider === 'openai' && (
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                    <div>
                      <label style={{ fontSize: 11, color: 'var(--text-muted)', display: 'block', marginBottom: 4 }}>OpenAI API Key</label>
                      <input type="password" placeholder={aiConfig.openAiKeyConfigured ? '••••••••••••••••' : 'sk-...'} onChange={e => setAiConfig({ ...aiConfig, openAiApiKey: e.target.value })}
                        style={{ width: '100%', padding: '8px 12px', borderRadius: 6, border: '1px solid var(--border-color)', background: 'rgba(255,255,255,0.03)', color: '#fff', fontSize: 13, fontFamily: 'var(--font-mono)' }} />
                      {aiConfig.openAiKeyConfigured && <span style={{ fontSize: 10, color: 'var(--color-success)' }}>✓ Key configured</span>}
                    </div>
                    <div>
                      <label style={{ fontSize: 11, color: 'var(--text-muted)', display: 'block', marginBottom: 4 }}>Model</label>
                      <select value={aiConfig.openAiModel ?? 'gpt-4o'} onChange={e => setAiConfig({ ...aiConfig, openAiModel: e.target.value })}
                        style={{ width: '100%', padding: '8px 12px', borderRadius: 6, border: '1px solid var(--border-color)', background: '#111', color: '#fff', fontSize: 13 }}>
                        <option value="gpt-4o">GPT-4o</option>
                        <option value="gpt-4o-mini">GPT-4o Mini</option>
                        <option value="gpt-4-turbo">GPT-4 Turbo</option>
                        <option value="o1-mini">o1-mini</option>
                      </select>
                    </div>
                  </div>
                )}

                {/* Anthropic settings */}
                {aiConfig.provider === 'anthropic' && (
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 10 }}>
                    <div>
                      <label style={{ fontSize: 11, color: 'var(--text-muted)', display: 'block', marginBottom: 4 }}>Anthropic API Key</label>
                      <input type="password" placeholder={aiConfig.anthropicKeyConfigured ? '••••••••••••••••' : 'sk-ant-...'} onChange={e => setAiConfig({ ...aiConfig, anthropicApiKey: e.target.value })}
                        style={{ width: '100%', padding: '8px 12px', borderRadius: 6, border: '1px solid var(--border-color)', background: 'rgba(255,255,255,0.03)', color: '#fff', fontSize: 13, fontFamily: 'var(--font-mono)' }} />
                      {aiConfig.anthropicKeyConfigured && <span style={{ fontSize: 10, color: 'var(--color-success)' }}>✓ Key configured</span>}
                    </div>
                    <div>
                      <label style={{ fontSize: 11, color: 'var(--text-muted)', display: 'block', marginBottom: 4 }}>Model</label>
                      <select value={aiConfig.anthropicModel ?? 'claude-sonnet-4-20250514'} onChange={e => setAiConfig({ ...aiConfig, anthropicModel: e.target.value })}
                        style={{ width: '100%', padding: '8px 12px', borderRadius: 6, border: '1px solid var(--border-color)', background: '#111', color: '#fff', fontSize: 13 }}>
                        <option value="claude-sonnet-4-20250514">Claude Sonnet 4</option>
                        <option value="claude-3-5-sonnet-20241022">Claude 3.5 Sonnet</option>
                        <option value="claude-3-5-haiku-20241022">Claude 3.5 Haiku</option>
                        <option value="claude-3-opus-20240229">Claude 3 Opus</option>
                      </select>
                    </div>
                  </div>
                )}

                {/* Max tokens */}
                <div>
                  <label style={{ fontSize: 11, color: 'var(--text-muted)', display: 'block', marginBottom: 4 }}>Max Tokens</label>
                  <input type="number" value={aiConfig.maxTokens ?? 4096} onChange={e => setAiConfig({ ...aiConfig, maxTokens: parseInt(e.target.value) || 4096 })}
                    style={{ width: 120, padding: '8px 12px', borderRadius: 6, border: '1px solid var(--border-color)', background: 'rgba(255,255,255,0.03)', color: '#fff', fontSize: 13 }} />
                </div>

                {/* Enable/disable toggle */}
                <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', padding: '8px 0', borderTop: '1px solid rgba(255,255,255,0.04)' }}>
                  <div>
                    <div style={{ fontSize: 13, fontWeight: 500, color: 'var(--text-primary)' }}>Enable AI Features</div>
                    <div style={{ fontSize: 11, color: 'rgba(255,255,255,0.35)' }}>Plan reviews, code suggestions, agent actions</div>
                  </div>
                  <button onClick={() => setAiConfig({ ...aiConfig, enabled: !aiConfig.enabled })} style={{
                    width: 40, height: 22, borderRadius: 11, border: 'none', cursor: 'pointer', position: 'relative', transition: 'background 0.2s',
                    background: aiConfig.enabled ? '#22c55e' : 'rgba(255,255,255,0.1)',
                  }}>
                    <div style={{ width: 16, height: 16, borderRadius: '50%', background: '#fff', position: 'absolute', top: 3, transition: 'left 0.2s', left: aiConfig.enabled ? 21 : 3 }} />
                  </button>
                </div>

                {/* Save button */}
                <button onClick={async () => {
                  setAiSaving(true); setAiSuccess(false);
                  try {
                    const updated = await updateAiConfig(aiConfig);
                    setAiConfig(updated); setAiSuccess(true);
                    setTimeout(() => setAiSuccess(false), 3000);
                  } catch {}
                  setAiSaving(false);
                }} disabled={aiSaving} style={{
                  padding: '8px 16px', borderRadius: 6, border: '1px solid var(--accent)', background: 'rgba(0,153,255,0.08)',
                  color: 'var(--accent)', fontSize: 12, fontWeight: 600, cursor: 'pointer', alignSelf: 'flex-start', fontFamily: 'var(--font-family)',
                }}>
                  {aiSaving ? 'Saving...' : aiSuccess ? '✓ Saved!' : 'Save AI Settings'}
                </button>
              </div>
            )}
            {!aiConfig && <div style={{ color: 'var(--text-ghost)', fontSize: 12 }}>Loading AI configuration...</div>}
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
