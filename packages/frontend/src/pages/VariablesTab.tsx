import React, { useState, useEffect, useRef, useCallback } from 'react';
import {
  listVariables, createVariable, deleteVariable, updateVariable,
  type WorkspaceVariableDto
} from '../api/client';
import Button from '../components/common/Button';
import Modal from '../components/common/Modal';
import SkeletonScreen from '../components/common/SkeletonScreen';
import EnvironmentVariableOverrides from '../components/workspace/EnvironmentVariableOverrides';
import styles from './VariablesTab.module.css';

interface VariablesTabProps {
  workspaceId: string;
}

const AWS_PRESETS: { key: string; desc: string; sensitive: boolean; placeholder: string }[] = [
  { key: 'AWS_ACCESS_KEY_ID', desc: 'AWS Access Key ID', sensitive: true, placeholder: 'AKIAIOSFODNN7EXAMPLE' },
  { key: 'AWS_SECRET_ACCESS_KEY', desc: 'AWS Secret Access Key', sensitive: true, placeholder: 'wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY' },
  { key: 'AWS_DEFAULT_REGION', desc: 'Default AWS Region', sensitive: false, placeholder: 'us-east-2' },
  { key: 'AWS_SESSION_TOKEN', desc: 'Session Token (for temporary creds)', sensitive: true, placeholder: 'FwoGZXIvYXdzE...' },
];

const AWS_REGIONS = [
  'us-east-1', 'us-east-2', 'us-west-1', 'us-west-2',
  'eu-west-1', 'eu-west-2', 'eu-west-3', 'eu-central-1', 'eu-north-1',
  'ap-southeast-1', 'ap-southeast-2', 'ap-northeast-1', 'ap-northeast-2', 'ap-south-1',
  'sa-east-1', 'ca-central-1', 'me-south-1', 'af-south-1',
];

const TF_COMMON_VARS: { key: string; desc: string }[] = [
  { key: 'environment', desc: 'Deployment environment name' },
  { key: 'project_name', desc: 'Project identifier' },
  { key: 'region', desc: 'AWS region for resources' },
];

type ImportTab = 'aws' | 'env' | 'json' | 'terraform';

const VariablesTab: React.FC<VariablesTabProps> = ({ workspaceId }) => {
  const [variables, setVariables] = useState<WorkspaceVariableDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  // Form state
  const [showForm, setShowForm] = useState(false);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [formKey, setFormKey] = useState('');
  const [formValue, setFormValue] = useState('');
  const [formDesc, setFormDesc] = useState('');
  const [formCategory, setFormCategory] = useState<'environment' | 'terraform'>('environment');
  const [formSensitive, setFormSensitive] = useState(false);
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);

  // UI state
  const [revealedIds, setRevealedIds] = useState<Set<string>>(new Set());
  const [activeTab, setActiveTab] = useState<'environment' | 'terraform'>('environment');
  const [searchQuery, setSearchQuery] = useState('');
  const [showDeleteConfirm, setShowDeleteConfirm] = useState<string | null>(null);
  const [showOverrides, setShowOverrides] = useState(false);

  // Import modal state
  const [showImportModal, setShowImportModal] = useState(false);
  const [importTab, setImportTab] = useState<ImportTab>('aws');
  const [importLoading, setImportLoading] = useState(false);
  const [importResult, setImportResult] = useState<{ success: number; skipped: number; errors: string[] } | null>(null);

  // AWS quick setup state
  const [awsAccessKey, setAwsAccessKey] = useState('');
  const [awsSecretKey, setAwsSecretKey] = useState('');
  const [awsRegion, setAwsRegion] = useState('us-east-2');
  const [awsSessionToken, setAwsSessionToken] = useState('');
  const [awsUseSessionToken, setAwsUseSessionToken] = useState(false);

  // ENV import state
  const [envText, setEnvText] = useState('');
  const [envDragOver, setEnvDragOver] = useState(false);

  // JSON import state
  const [jsonText, setJsonText] = useState('');
  const [jsonCategory, setJsonCategory] = useState<'terraform' | 'environment'>('terraform');

  // Terraform HCL import state
  const [hclText, setHclText] = useState('');

  const fileInputRef = useRef<HTMLInputElement>(null);
  const jsonFileRef = useRef<HTMLInputElement>(null);
  const hclFileRef = useRef<HTMLInputElement>(null);

  // Toast notification
  const [toast, setToast] = useState<{ message: string; type: 'success' | 'error' | 'info' } | null>(null);

  const showToast = useCallback((message: string, type: 'success' | 'error' | 'info' = 'success') => {
    setToast({ message, type });
    setTimeout(() => setToast(null), 4000);
  }, []);

  const fetchVars = async () => {
    setLoading(true);
    setError(null);
    try {
      const data = await listVariables(workspaceId);
      setVariables(data);
    } catch (err: any) {
      setError(err?.message ?? 'Failed to load variables');
    }
    setLoading(false);
  };

  useEffect(() => { fetchVars(); }, [workspaceId]);

  // Derived data
  const envVars = variables.filter(v => v.category === 'environment');
  const tfVars = variables.filter(v => v.category === 'terraform');
  const currentVars = activeTab === 'environment' ? envVars : tfVars;
  const filteredVars = searchQuery
    ? currentVars.filter(v => v.key.toLowerCase().includes(searchQuery.toLowerCase()))
    : currentVars;

  const hasAwsKeyId = variables.some(v => v.key === 'AWS_ACCESS_KEY_ID');
  const hasAwsSecret = variables.some(v => v.key === 'AWS_SECRET_ACCESS_KEY');
  const hasAwsRegion = variables.some(v => v.key === 'AWS_DEFAULT_REGION');
  const awsComplete = hasAwsKeyId && hasAwsSecret && hasAwsRegion;

  // Form handlers
  const resetForm = () => {
    setFormKey(''); setFormValue(''); setFormDesc('');
    setFormCategory('environment'); setFormSensitive(false);
    setFormError(null); setEditingId(null); setShowForm(false);
  };

  const openAddForm = (category: 'environment' | 'terraform' = activeTab) => {
    resetForm();
    setFormCategory(category);
    setShowForm(true);
  };

  const openEdit = (v: WorkspaceVariableDto) => {
    setEditingId(v.id);
    setFormKey(v.key);
    setFormValue('');
    setFormDesc(v.description ?? '');
    setFormCategory(v.category as any);
    setFormSensitive(v.sensitive);
    setFormError(null);
    setShowForm(true);
  };

  const handleSave = async () => {
    if (!formKey.trim()) { setFormError('Key is required'); return; }
    if (!editingId && !formValue.trim()) { setFormError('Value is required'); return; }

    setSaving(true);
    setFormError(null);
    try {
      if (editingId) {
        await updateVariable(workspaceId, editingId, {
          value: formValue.trim() || undefined,
          description: formDesc.trim() || undefined,
          sensitive: formSensitive,
        });
      } else {
        await createVariable(workspaceId, {
          key: formKey.trim(),
          value: formValue.trim(),
          description: formDesc.trim() || undefined,
          category: formCategory,
          sensitive: formSensitive,
        });
      }
      resetForm();
      await fetchVars();
      showToast(editingId ? 'Variable updated' : 'Variable created');
    } catch (err: any) {
      setFormError(err?.message ?? 'Failed to save');
    }
    setSaving(false);
  };

  const handleDelete = async (id: string) => {
    await deleteVariable(workspaceId, id);
    setShowDeleteConfirm(null);
    await fetchVars();
    showToast('Variable deleted');
  };

  // --- Import handlers ---

  const resetImportModal = () => {
    setImportResult(null);
    setAwsAccessKey(''); setAwsSecretKey(''); setAwsRegion('us-east-2');
    setAwsSessionToken(''); setAwsUseSessionToken(false);
    setEnvText(''); setJsonText(''); setHclText('');
    setJsonCategory('terraform');
  };

  const openImportModal = (tab?: ImportTab) => {
    resetImportModal();
    setImportTab(tab ?? 'aws');
    setShowImportModal(true);
  };

  const importVariables = async (vars: { key: string; value: string; desc?: string; category: string; sensitive: boolean }[]) => {
    setImportLoading(true);
    let success = 0, skipped = 0;
    const errors: string[] = [];

    for (const v of vars) {
      try {
        await createVariable(workspaceId, {
          key: v.key,
          value: v.value,
          description: v.desc,
          category: v.category,
          sensitive: v.sensitive,
        });
        success++;
      } catch (err: any) {
        if (err?.message?.includes('DUPLICATE') || err?.message?.includes('already exists')) {
          skipped++;
        } else {
          errors.push(`${v.key}: ${err?.message ?? 'Unknown error'}`);
        }
      }
    }

    setImportResult({ success, skipped, errors });
    setImportLoading(false);
    await fetchVars();

    if (success > 0 && errors.length === 0) {
      showToast(`Imported ${success} variable(s)${skipped > 0 ? `, ${skipped} skipped (already exist)` : ''}`);
    }
  };

  // AWS Quick Setup
  const handleAwsImport = async () => {
    if (!awsAccessKey.trim() || !awsSecretKey.trim()) return;

    const vars: { key: string; value: string; desc?: string; category: string; sensitive: boolean }[] = [
      { key: 'AWS_ACCESS_KEY_ID', value: awsAccessKey.trim(), desc: 'AWS Access Key ID', category: 'environment', sensitive: true },
      { key: 'AWS_SECRET_ACCESS_KEY', value: awsSecretKey.trim(), desc: 'AWS Secret Access Key', category: 'environment', sensitive: true },
      { key: 'AWS_DEFAULT_REGION', value: awsRegion, desc: 'Default AWS Region', category: 'environment', sensitive: false },
    ];

    if (awsUseSessionToken && awsSessionToken.trim()) {
      vars.push({ key: 'AWS_SESSION_TOKEN', value: awsSessionToken.trim(), desc: 'AWS Session Token', category: 'environment', sensitive: true });
    }

    await importVariables(vars);
  };

  // ENV file import
  const parseEnvText = (text: string): { key: string; value: string; category: string; sensitive: boolean }[] => {
    const results: { key: string; value: string; category: string; sensitive: boolean }[] = [];
    const lines = text.split('\n');

    for (const line of lines) {
      const trimmed = line.trim();
      if (!trimmed || trimmed.startsWith('#') || trimmed.startsWith('//')) continue;

      const eqIdx = trimmed.indexOf('=');
      if (eqIdx <= 0) continue;

      const key = trimmed.substring(0, eqIdx).trim();
      let value = trimmed.substring(eqIdx + 1).trim();
      // Remove surrounding quotes
      if ((value.startsWith('"') && value.endsWith('"')) || (value.startsWith("'") && value.endsWith("'"))) {
        value = value.slice(1, -1);
      }
      if (!key || !value) continue;

      const isSensitive = /secret|password|token|key/i.test(key) && !/region|endpoint|url|name/i.test(key);
      const category = key.startsWith('TF_VAR_') ? 'terraform' : 'environment';

      results.push({ key, value, category, sensitive: isSensitive });
    }
    return results;
  };

  const handleEnvImport = async () => {
    const parsed = parseEnvText(envText);
    if (parsed.length === 0) return;
    await importVariables(parsed);
  };

  // JSON import (tfvars.json format)
  const handleJsonImport = async () => {
    try {
      const obj = JSON.parse(jsonText);
      if (typeof obj !== 'object' || Array.isArray(obj)) {
        setImportResult({ success: 0, skipped: 0, errors: ['JSON must be a flat object with key-value pairs'] });
        return;
      }

      const vars: { key: string; value: string; category: string; sensitive: boolean }[] = [];
      for (const [key, val] of Object.entries(obj)) {
        const strVal = typeof val === 'string' ? val : JSON.stringify(val);
        const isSensitive = /secret|password|token|key/i.test(key) && !/region|endpoint|url|name/i.test(key);
        vars.push({ key, value: strVal, category: jsonCategory, sensitive: isSensitive });
      }

      await importVariables(vars);
    } catch {
      setImportResult({ success: 0, skipped: 0, errors: ['Invalid JSON format'] });
    }
  };

  // HCL variable block parser
  const parseHclVariables = (text: string): { key: string; defaultValue?: string; desc?: string }[] => {
    const results: { key: string; defaultValue?: string; desc?: string }[] = [];
    const varRegex = /variable\s+"([^"]+)"\s*\{([^}]*)\}/g;
    let match;

    while ((match = varRegex.exec(text)) !== null) {
      const name = match[1];
      const body = match[2];

      let defaultValue: string | undefined;
      const defaultMatch = body.match(/default\s*=\s*"([^"]*)"/);
      if (defaultMatch) defaultValue = defaultMatch[1];

      let desc: string | undefined;
      const descMatch = body.match(/description\s*=\s*"([^"]*)"/);
      if (descMatch) desc = descMatch[1];

      results.push({ key: name, defaultValue, desc });
    }
    return results;
  };

  const handleHclImport = async () => {
    const parsed = parseHclVariables(hclText);
    if (parsed.length === 0) {
      setImportResult({ success: 0, skipped: 0, errors: ['No variable blocks found. Expected format: variable "name" { default = "value" }'] });
      return;
    }

    const vars = parsed
      .filter(v => v.defaultValue !== undefined)
      .map(v => ({
        key: v.key,
        value: v.defaultValue!,
        desc: v.desc,
        category: 'terraform' as const,
        sensitive: /secret|password|token|key/i.test(v.key),
      }));

    if (vars.length === 0) {
      setImportResult({ success: 0, skipped: 0, errors: ['Variables found but none have default values. Add values manually or use JSON import.'] });
      return;
    }

    await importVariables(vars);
  };

  // File drop handlers
  const handleEnvFileDrop = (e: React.DragEvent) => {
    e.preventDefault();
    setEnvDragOver(false);
    const file = e.dataTransfer.files[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => setEnvText(reader.result as string);
    reader.readAsText(file);
  };

  const handleFileInput = (e: React.ChangeEvent<HTMLInputElement>, setter: (v: string) => void) => {
    const file = e.target.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => setter(reader.result as string);
    reader.readAsText(file);
    e.target.value = '';
  };

  const toggleReveal = (id: string) => {
    setRevealedIds(prev => {
      const next = new Set(prev);
      next.has(id) ? next.delete(id) : next.add(id);
      return next;
    });
  };

  // Preview parsed variables
  const envPreview = envText ? parseEnvText(envText) : [];
  const hclPreview = hclText ? parseHclVariables(hclText) : [];

  let jsonPreview: { key: string; value: string }[] = [];
  try {
    const obj = JSON.parse(jsonText);
    if (typeof obj === 'object' && !Array.isArray(obj)) {
      jsonPreview = Object.entries(obj).map(([k, v]) => ({ key: k, value: typeof v === 'string' ? v : JSON.stringify(v) }));
    }
  } catch { /* ignore */ }

  if (loading) return <SkeletonScreen variant="table" rows={5} columns={4} />;
  if (error) return <div className={styles.errorBanner}>⚠ {error} <Button variant="secondary" size="sm" onClick={fetchVars}>Retry</Button></div>;

  return (
    <div className={styles.container}>
      {/* Toast */}
      {toast && (
        <div className={`${styles.toast} ${styles[`toast_${toast.type}`]}`}>
          <span>{toast.type === 'success' ? '✓' : toast.type === 'error' ? '✕' : 'ℹ'}</span>
          {toast.message}
        </div>
      )}

      {/* AWS Credentials Status Banner */}
      <div className={`${styles.credsBanner} ${awsComplete ? styles.credsComplete : styles.credsIncomplete}`}>
        <div className={styles.credsLeft}>
          <span className={styles.credsIcon}>{awsComplete ? '✅' : '🔑'}</span>
          <div>
            <strong>{awsComplete ? 'AWS Credentials Configured' : 'AWS Credentials Required'}</strong>
            <p>{awsComplete
              ? 'Your workspace has AWS credentials set. Terraform plans will run against your AWS account.'
              : 'Add your AWS credentials to run Terraform plans against real infrastructure.'
            }</p>
          </div>
        </div>
        <div className={styles.credsChecks}>
          <span className={hasAwsKeyId ? styles.checkOk : styles.checkMissing}>
            {hasAwsKeyId ? '✓' : '○'} Access Key ID
          </span>
          <span className={hasAwsSecret ? styles.checkOk : styles.checkMissing}>
            {hasAwsSecret ? '✓' : '○'} Secret Access Key
          </span>
          <span className={hasAwsRegion ? styles.checkOk : styles.checkMissing}>
            {hasAwsRegion ? '✓' : '○'} Default Region
          </span>
        </div>
        {!awsComplete && (
          <div className={styles.credsActions}>
            <button className={styles.presetBtn} onClick={() => openImportModal('aws')}>
              ⚡ Quick Setup AWS
            </button>
          </div>
        )}
      </div>

      {/* Toolbar */}
      <div className={styles.toolbar}>
        <div className={styles.tabs}>
          <button
            className={`${styles.tab} ${activeTab === 'environment' ? styles.tabActive : ''}`}
            onClick={() => setActiveTab('environment')}
          >
            Environment Variables <span className={styles.tabCount}>{envVars.length}</span>
          </button>
          <button
            className={`${styles.tab} ${activeTab === 'terraform' ? styles.tabActive : ''}`}
            onClick={() => setActiveTab('terraform')}
          >
            Terraform Variables <span className={styles.tabCount}>{tfVars.length}</span>
          </button>
        </div>
        <div className={styles.toolbarRight}>
          <input
            className={styles.searchInput}
            type="search"
            placeholder="Filter variables..."
            value={searchQuery}
            onChange={e => setSearchQuery(e.target.value)}
          />
          <div className={styles.toolbarActions}>
            <button
              className={`${styles.importBtn} ${showOverrides ? styles.importBtnActive : ''}`}
              onClick={() => setShowOverrides(o => !o)}
              title="Per-environment variable overrides"
            >
              🌐 Overrides
            </button>
            <button className={styles.importBtn} onClick={() => openImportModal()} title="Import variables">
              <svg width="14" height="14" viewBox="0 0 16 16" fill="currentColor"><path d="M8 1a.5.5 0 0 1 .5.5v5.793l2.146-2.147a.5.5 0 0 1 .708.708l-3 3a.5.5 0 0 1-.708 0l-3-3a.5.5 0 1 1 .708-.708L7.5 7.293V1.5A.5.5 0 0 1 8 1zM2 13.5a.5.5 0 0 1 .5-.5h11a.5.5 0 0 1 0 1h-11a.5.5 0 0 1-.5-.5z"/></svg>
              Import
            </button>
            <Button variant="primary" size="sm" onClick={() => openAddForm()}>
              + Add Variable
            </Button>
          </div>
        </div>
      </div>

      {/* Environment Variable Overrides matrix */}
      {showOverrides && (
        <div className={styles.overridesPanel}>
          <EnvironmentVariableOverrides workspaceId={workspaceId} variables={variables} />
        </div>
      )}

      {/* Add/Edit Form */}
      {showForm && (
        <div className={styles.form}>
          <div className={styles.formHeader}>
            <h4>{editingId ? 'Edit Variable' : 'Add Variable'}</h4>
            <button className={styles.formClose} onClick={resetForm}>✕</button>
          </div>
          <div className={styles.formGrid}>
            <div className={styles.formField}>
              <label>Key</label>
              <input
                value={formKey}
                onChange={e => setFormKey(e.target.value)}
                placeholder="VARIABLE_NAME"
                disabled={!!editingId}
                autoFocus
              />
            </div>
            <div className={styles.formField}>
              <label>Value</label>
              <input
                type={formSensitive ? 'password' : 'text'}
                value={formValue}
                onChange={e => setFormValue(e.target.value)}
                placeholder={editingId ? '(unchanged)' : 'Enter value...'}
              />
            </div>
            <div className={styles.formField}>
              <label>Description</label>
              <input value={formDesc} onChange={e => setFormDesc(e.target.value)} placeholder="Optional description" />
            </div>
            <div className={styles.formField}>
              <label>Category</label>
              <select value={formCategory} onChange={e => setFormCategory(e.target.value as any)} disabled={!!editingId}>
                <option value="environment">Environment Variable</option>
                <option value="terraform">Terraform Variable (TF_VAR_)</option>
              </select>
            </div>
          </div>
          <div className={styles.formFooter}>
            <label className={styles.sensitiveToggle}>
              <input type="checkbox" checked={formSensitive} onChange={e => setFormSensitive(e.target.checked)} />
              <span className={styles.toggleTrack}><span className={styles.toggleThumb} /></span>
              Sensitive
            </label>
            {formError && <span className={styles.formError}>⚠ {formError}</span>}
            <div className={styles.formActions}>
              <Button variant="secondary" size="sm" onClick={resetForm}>Cancel</Button>
              <Button variant="primary" size="sm" onClick={handleSave} loading={saving}>
                {editingId ? 'Update' : 'Save Variable'}
              </Button>
            </div>
          </div>
        </div>
      )}

      {/* Variable List */}
      {filteredVars.length === 0 ? (
        <div className={styles.emptyState}>
          <span className={styles.emptyIcon}>{activeTab === 'environment' ? '🌍' : '📐'}</span>
          <h4>No {activeTab === 'environment' ? 'environment' : 'Terraform'} variables</h4>
          <p>
            {activeTab === 'environment'
              ? 'Environment variables are injected into the execution environment (e.g., AWS_ACCESS_KEY_ID).'
              : 'Terraform variables are passed via TF_VAR_ prefix (e.g., TF_VAR_region).'}
          </p>
          <div className={styles.emptyActions}>
            <Button variant="primary" size="sm" onClick={() => openAddForm()}>+ Add Variable</Button>
            <Button variant="secondary" size="sm" onClick={() => openImportModal(activeTab === 'environment' ? 'aws' : 'json')}>
              Import
            </Button>
          </div>
        </div>
      ) : (
        <div className={styles.varList}>
          {filteredVars.map(v => (
            <div key={v.id} className={styles.varRow}>
              <div className={styles.varKey}>
                <span className={styles.keyName}>{v.key}</span>
                {v.sensitive && <span className={styles.sensitiveBadge}>🔒 Sensitive</span>}
              </div>
              <div className={styles.varValue}>
                {v.sensitive ? (
                  <>
                    <code>{revealedIds.has(v.id) ? v.value : '••••••••••••'}</code>
                    <button className={styles.revealBtn} onClick={() => toggleReveal(v.id)} title={revealedIds.has(v.id) ? 'Hide' : 'Reveal'} aria-label={revealedIds.has(v.id) ? `Hide value for ${v.key}` : `Reveal value for ${v.key}`}>
                      {revealedIds.has(v.id) ? '🙈' : '👁'}
                    </button>
                  </>
                ) : (
                  <code>{v.value}</code>
                )}
              </div>
              {v.description && <div className={styles.varDesc}>{v.description}</div>}
              <div className={styles.varActions}>
                <button className={styles.actionBtn} onClick={() => openEdit(v)} title="Edit">✏️</button>
                <button className={styles.actionBtn} onClick={() => setShowDeleteConfirm(v.id)} title="Delete">🗑</button>
              </div>
            </div>
          ))}
        </div>
      )}

      {/* Suggested Variables */}
      {activeTab === 'terraform' && tfVars.length === 0 && (
        <div className={styles.suggestions}>
          <h4>Common Terraform Variables</h4>
          <div className={styles.suggestionList}>
            {TF_COMMON_VARS.map(v => (
              <button key={v.key} className={styles.suggestionBtn} onClick={() => { openAddForm('terraform'); setFormKey(v.key); setFormDesc(v.desc); }}>
                <span className={styles.suggestionKey}>{v.key}</span>
                <span className={styles.suggestionDesc}>{v.desc}</span>
              </button>
            ))}
          </div>
        </div>
      )}

      {/* ===== IMPORT MODAL ===== */}
      <Modal open={showImportModal} onClose={() => { setShowImportModal(false); resetImportModal(); }} title="Import Variables">
        <div className={styles.importModal}>
          {/* Import tabs */}
          <div className={styles.importTabs}>
            <button className={`${styles.importTab} ${importTab === 'aws' ? styles.importTabActive : ''}`} onClick={() => { setImportTab('aws'); setImportResult(null); }}>
              <span className={styles.importTabIcon}>☁️</span> AWS Credentials
            </button>
            <button className={`${styles.importTab} ${importTab === 'env' ? styles.importTabActive : ''}`} onClick={() => { setImportTab('env'); setImportResult(null); }}>
              <span className={styles.importTabIcon}>📋</span> .env File
            </button>
            <button className={`${styles.importTab} ${importTab === 'json' ? styles.importTabActive : ''}`} onClick={() => { setImportTab('json'); setImportResult(null); }}>
              <span className={styles.importTabIcon}>{ }</span> JSON / tfvars
            </button>
            <button className={`${styles.importTab} ${importTab === 'terraform' ? styles.importTabActive : ''}`} onClick={() => { setImportTab('terraform'); setImportResult(null); }}>
              <span className={styles.importTabIcon}>📐</span> HCL Variables
            </button>
          </div>

          {/* Import result banner */}
          {importResult && (
            <div className={`${styles.importResultBanner} ${importResult.errors.length > 0 ? styles.importResultError : styles.importResultSuccess}`}>
              {importResult.errors.length > 0 ? (
                <>
                  <strong>⚠ Import completed with errors</strong>
                  <p>{importResult.success} imported, {importResult.skipped} skipped, {importResult.errors.length} failed</p>
                  <ul>{importResult.errors.map((e, i) => <li key={i}>{e}</li>)}</ul>
                </>
              ) : (
                <>
                  <strong>✓ Import successful</strong>
                  <p>{importResult.success} variable(s) imported{importResult.skipped > 0 ? `, ${importResult.skipped} skipped (already exist)` : ''}</p>
                </>
              )}
            </div>
          )}

          {/* AWS Quick Setup */}
          {importTab === 'aws' && (
            <div className={styles.importContent}>
              <div className={styles.importDesc}>
                <p>Quickly configure AWS credentials for this workspace. These are stored as sensitive environment variables and injected during Terraform execution.</p>
                <div className={styles.importHint}>
                  <strong>💡 Where to get these?</strong>
                  <span>AWS Console → IAM → Users → Security credentials → Create access key</span>
                </div>
              </div>
              <div className={styles.awsForm}>
                <div className={styles.awsField}>
                  <label>Access Key ID <span className={styles.required}>*</span></label>
                  <input
                    type="password"
                    value={awsAccessKey}
                    onChange={e => setAwsAccessKey(e.target.value)}
                    placeholder="AKIAIOSFODNN7EXAMPLE"
                    autoComplete="off"
                  />
                  <span className={styles.fieldHint}>Starts with AKIA for long-term keys or ASIA for temporary</span>
                </div>
                <div className={styles.awsField}>
                  <label>Secret Access Key <span className={styles.required}>*</span></label>
                  <input
                    type="password"
                    value={awsSecretKey}
                    onChange={e => setAwsSecretKey(e.target.value)}
                    placeholder="wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"
                    autoComplete="off"
                  />
                </div>
                <div className={styles.awsField}>
                  <label>Default Region</label>
                  <select value={awsRegion} onChange={e => setAwsRegion(e.target.value)}>
                    {AWS_REGIONS.map(r => <option key={r} value={r}>{r}</option>)}
                  </select>
                </div>
                <div className={styles.awsSessionToggle}>
                  <label className={styles.sensitiveToggle}>
                    <input type="checkbox" checked={awsUseSessionToken} onChange={e => setAwsUseSessionToken(e.target.checked)} />
                    <span className={styles.toggleTrack}><span className={styles.toggleThumb} /></span>
                    Use Session Token (temporary credentials)
                  </label>
                </div>
                {awsUseSessionToken && (
                  <div className={styles.awsField}>
                    <label>Session Token</label>
                    <input
                      type="password"
                      value={awsSessionToken}
                      onChange={e => setAwsSessionToken(e.target.value)}
                      placeholder="FwoGZXIvYXdzE..."
                      autoComplete="off"
                    />
                  </div>
                )}
              </div>
              <div className={styles.importActions}>
                <Button variant="secondary" size="sm" onClick={() => setShowImportModal(false)}>Cancel</Button>
                <Button
                  variant="primary" size="sm"
                  onClick={handleAwsImport}
                  loading={importLoading}
                  disabled={!awsAccessKey.trim() || !awsSecretKey.trim()}
                >
                  Save AWS Credentials
                </Button>
              </div>
            </div>
          )}

          {/* ENV File Import */}
          {importTab === 'env' && (
            <div className={styles.importContent}>
              <div className={styles.importDesc}>
                <p>Import variables from a <code>.env</code> file or paste KEY=VALUE pairs. Lines starting with <code>#</code> are ignored.</p>
              </div>
              <div
                className={`${styles.dropZone} ${envDragOver ? styles.dropZoneActive : ''}`}
                onDragOver={e => { e.preventDefault(); setEnvDragOver(true); }}
                onDragLeave={() => setEnvDragOver(false)}
                onDrop={handleEnvFileDrop}
              >
                {!envText ? (
                  <>
                    <span className={styles.dropIcon}>📄</span>
                    <p>Drag & drop a .env file here</p>
                    <span className={styles.dropOr}>or</span>
                    <button className={styles.browseBtn} onClick={() => fileInputRef.current?.click()}>
                      Browse Files
                    </button>
                    <input ref={fileInputRef} type="file" accept=".env,.txt,.cfg" onChange={e => handleFileInput(e, setEnvText)} style={{ display: 'none' }} />
                  </>
                ) : (
                  <div className={styles.dropZoneLoaded}>
                    <span>✓ File loaded</span>
                    <button className={styles.clearBtn} onClick={() => setEnvText('')}>Clear</button>
                  </div>
                )}
              </div>
              <textarea
                className={styles.importTextarea}
                value={envText}
                onChange={e => setEnvText(e.target.value)}
                placeholder={`# AWS Credentials\nAWS_ACCESS_KEY_ID=AKIA...\nAWS_SECRET_ACCESS_KEY=wJalr...\nAWS_DEFAULT_REGION=us-east-2\n\n# Terraform Variables\nTF_VAR_environment=dev\nTF_VAR_project_name=my-project`}
                rows={8}
              />
              {envPreview.length > 0 && (
                <div className={styles.previewSection}>
                  <h5>Preview ({envPreview.length} variables detected)</h5>
                  <div className={styles.previewList}>
                    {envPreview.map((v, i) => (
                      <div key={i} className={styles.previewRow}>
                        <span className={styles.previewKey}>{v.key}</span>
                        <span className={styles.previewCategory}>{v.category}</span>
                        {v.sensitive && <span className={styles.previewSensitive}>🔒</span>}
                      </div>
                    ))}
                  </div>
                </div>
              )}
              <div className={styles.importActions}>
                <Button variant="secondary" size="sm" onClick={() => setShowImportModal(false)}>Cancel</Button>
                <Button variant="primary" size="sm" onClick={handleEnvImport} loading={importLoading} disabled={envPreview.length === 0}>
                  Import {envPreview.length} Variable(s)
                </Button>
              </div>
            </div>
          )}

          {/* JSON / tfvars Import */}
          {importTab === 'json' && (
            <div className={styles.importContent}>
              <div className={styles.importDesc}>
                <p>Import from a <code>terraform.tfvars.json</code> file or paste JSON. Keys become variable names, values become variable values.</p>
              </div>
              <div className={styles.jsonCategoryPicker}>
                <label>Import as:</label>
                <select value={jsonCategory} onChange={e => setJsonCategory(e.target.value as any)}>
                  <option value="terraform">Terraform Variables (TF_VAR_)</option>
                  <option value="environment">Environment Variables</option>
                </select>
                <button className={styles.browseBtn} onClick={() => jsonFileRef.current?.click()}>
                  📁 Load File
                </button>
                <input ref={jsonFileRef} type="file" accept=".json,.tfvars" onChange={e => handleFileInput(e, setJsonText)} style={{ display: 'none' }} />
              </div>
              <textarea
                className={styles.importTextarea}
                value={jsonText}
                onChange={e => setJsonText(e.target.value)}
                placeholder={`{\n  "access_key": "AKIA...",\n  "secret_key": "wJalr...",\n  "account_region": "us-east-2",\n  "environment": "dev"\n}`}
                rows={8}
              />
              {jsonPreview.length > 0 && (
                <div className={styles.previewSection}>
                  <h5>Preview ({jsonPreview.length} variables detected)</h5>
                  <div className={styles.previewList}>
                    {jsonPreview.map((v, i) => (
                      <div key={i} className={styles.previewRow}>
                        <span className={styles.previewKey}>{jsonCategory === 'terraform' ? `TF_VAR_${v.key}` : v.key}</span>
                        <span className={styles.previewValue}>{v.value.length > 30 ? v.value.slice(0, 30) + '...' : v.value}</span>
                      </div>
                    ))}
                  </div>
                </div>
              )}
              <div className={styles.importActions}>
                <Button variant="secondary" size="sm" onClick={() => setShowImportModal(false)}>Cancel</Button>
                <Button variant="primary" size="sm" onClick={handleJsonImport} loading={importLoading} disabled={jsonPreview.length === 0}>
                  Import {jsonPreview.length} Variable(s)
                </Button>
              </div>
            </div>
          )}

          {/* HCL Variable Blocks Import */}
          {importTab === 'terraform' && (
            <div className={styles.importContent}>
              <div className={styles.importDesc}>
                <p>Parse <code>variable</code> blocks from <code>.tf</code> files. Only variables with <code>default</code> values will be imported.</p>
              </div>
              <div className={styles.jsonCategoryPicker}>
                <button className={styles.browseBtn} onClick={() => hclFileRef.current?.click()}>
                  📁 Load .tf File
                </button>
                <input ref={hclFileRef} type="file" accept=".tf" onChange={e => handleFileInput(e, setHclText)} style={{ display: 'none' }} />
              </div>
              <textarea
                className={styles.importTextarea}
                value={hclText}
                onChange={e => setHclText(e.target.value)}
                placeholder={`variable "region" {\n  description = "AWS region"\n  default     = "us-east-2"\n}\n\nvariable "environment" {\n  description = "Environment name"\n  default     = "dev"\n}`}
                rows={8}
              />
              {hclPreview.length > 0 && (
                <div className={styles.previewSection}>
                  <h5>Preview ({hclPreview.length} variable blocks found)</h5>
                  <div className={styles.previewList}>
                    {hclPreview.map((v, i) => (
                      <div key={i} className={styles.previewRow}>
                        <span className={styles.previewKey}>{v.key}</span>
                        <span className={styles.previewValue}>{v.defaultValue ?? '(no default)'}</span>
                        {v.desc && <span className={styles.previewDesc}>{v.desc}</span>}
                      </div>
                    ))}
                  </div>
                </div>
              )}
              <div className={styles.importActions}>
                <Button variant="secondary" size="sm" onClick={() => setShowImportModal(false)}>Cancel</Button>
                <Button
                  variant="primary" size="sm"
                  onClick={handleHclImport}
                  loading={importLoading}
                  disabled={hclPreview.filter(v => v.defaultValue).length === 0}
                >
                  Import {hclPreview.filter(v => v.defaultValue).length} Variable(s)
                </Button>
              </div>
            </div>
          )}
        </div>
      </Modal>

      {/* Delete Confirmation */}
      <Modal open={!!showDeleteConfirm} onClose={() => setShowDeleteConfirm(null)} title="Delete Variable">
        <p>Are you sure you want to delete this variable? This action cannot be undone.</p>
        <div style={{ display: 'flex', justifyContent: 'flex-end', gap: 'var(--space-3)', marginTop: 'var(--space-4)' }}>
          <Button variant="secondary" size="sm" onClick={() => setShowDeleteConfirm(null)}>Cancel</Button>
          <Button variant="danger" size="sm" onClick={() => showDeleteConfirm && handleDelete(showDeleteConfirm)}>Delete</Button>
        </div>
      </Modal>
    </div>
  );
};

export default VariablesTab;
