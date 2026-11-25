import React, { useState, useEffect, useCallback } from 'react';
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import {
  listPolicySets, createPolicySet, updatePolicySet, deletePolicySet, dryRunPolicySet,
  listWorkspaces, listRuns,
  type PolicySetDto, type PolicyRuleDto, type DryRunResultDto, type WorkspaceDetail, type Run,
} from '../api/client';
import styles from './PolicySetsPage.module.css';

function getOrgId(): string {
  return sessionStorage.getItem('selected_org') ?? localStorage.getItem('selected_org') ?? '';
}

const CONDITION_TYPES = [
  { value: 'resource_count_limit', label: 'Resource Count Limit', desc: 'Limit total resource creates/deletes' },
  { value: 'resource_type_blocked', label: 'Blocked Resource Types', desc: 'Block specific resource types' },
  { value: 'resource_type_required_tags', label: 'Required Tags', desc: 'Require tags on resource types' },
  { value: 'cost_limit', label: 'Cost Limit', desc: 'Max monthly cost threshold' },
  { value: 'attribute_check', label: 'Attribute Check', desc: 'Check resource attribute values' },
  { value: 'region_restriction', label: 'Region Restriction', desc: 'Restrict allowed AWS regions' },
];

const SEVERITIES = [
  { value: 'Advisory', label: 'Advisory' },
  { value: 'SoftMandatory', label: 'Soft Mandatory' },
  { value: 'HardMandatory', label: 'Hard Mandatory' },
];

interface RuleForm {
  name: string;
  description: string;
  severity: string;
  conditionType: string;
  conditionParams: Record<string, any>;
}

function defaultParams(conditionType: string): Record<string, any> {
  switch (conditionType) {
    case 'resource_count_limit': return { maxCount: 50 };
    case 'resource_type_blocked': return { blockedTypes: [] };
    case 'resource_type_required_tags': return { resourceTypes: [], requiredTags: [] };
    case 'cost_limit': return { maxMonthlyCost: 500 };
    case 'attribute_check': return { resourceType: '', attribute: '', expectedValue: '' };
    case 'region_restriction': return { allowedRegions: [] };
    default: return {};
  }
}

function sevClass(sev: string) {
  if (sev === 'Advisory') return styles.sevAdvisory;
  if (sev === 'SoftMandatory') return styles.sevSoft;
  return styles.sevHard;
}

// ─── Tag/List Input ───
const TagListInput: React.FC<{ items: string[]; onChange: (items: string[]) => void; placeholder?: string }> = ({ items, onChange, placeholder }) => {
  const [val, setVal] = useState('');
  const add = () => { const v = val.trim(); if (v && !items.includes(v)) { onChange([...items, v]); setVal(''); } };
  return (
    <div>
      <div className={styles.tagInput}>
        <input className={`${styles.input} ${styles.tagInputField}`} value={val} onChange={e => setVal(e.target.value)} placeholder={placeholder}
          onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); add(); } }} />
        <button type="button" className={styles.tagAddBtn} onClick={add}>Add</button>
      </div>
      {items.length > 0 && (
        <div className={styles.tagList}>
          {items.map(t => (
            <span key={t} className={styles.tag}>{t}<button type="button" className={styles.tagRemove} onClick={() => onChange(items.filter(x => x !== t))}>×</button></span>
          ))}
        </div>
      )}
    </div>
  );
};

// ─── Condition Params Editor ───
const ConditionParamsEditor: React.FC<{ conditionType: string; params: Record<string, any>; onChange: (p: Record<string, any>) => void }> = ({ conditionType, params, onChange }) => {
  switch (conditionType) {
    case 'resource_count_limit':
      return (
        <div className={styles.paramField}>
          <div className={styles.paramLabel}>Max Resource Count</div>
          <input type="number" className={styles.input} value={params.maxCount ?? 50} onChange={e => onChange({ ...params, maxCount: parseInt(e.target.value) || 0 })} />
        </div>
      );
    case 'resource_type_blocked':
      return (
        <div className={styles.paramField}>
          <div className={styles.paramLabel}>Blocked Resource Types</div>
          <TagListInput items={params.blockedTypes ?? []} onChange={v => onChange({ ...params, blockedTypes: v })} placeholder="e.g. aws_iam_user" />
        </div>
      );
    case 'resource_type_required_tags':
      return (
        <>
          <div className={styles.paramField}>
            <div className={styles.paramLabel}>Resource Types to Check</div>
            <TagListInput items={params.resourceTypes ?? []} onChange={v => onChange({ ...params, resourceTypes: v })} placeholder="e.g. aws_instance" />
          </div>
          <div className={styles.paramField}>
            <div className={styles.paramLabel}>Required Tag Keys</div>
            <TagListInput items={params.requiredTags ?? []} onChange={v => onChange({ ...params, requiredTags: v })} placeholder="e.g. Environment" />
          </div>
        </>
      );
    case 'cost_limit':
      return (
        <div className={styles.paramField}>
          <div className={styles.paramLabel}>Max Monthly Cost ($)</div>
          <input type="number" className={styles.input} value={params.maxMonthlyCost ?? 500} onChange={e => onChange({ ...params, maxMonthlyCost: parseFloat(e.target.value) || 0 })} />
        </div>
      );
    case 'attribute_check':
      return (
        <>
          <div className={styles.paramField}>
            <div className={styles.paramLabel}>Resource Type</div>
            <input className={styles.input} value={params.resourceType ?? ''} onChange={e => onChange({ ...params, resourceType: e.target.value })} placeholder="e.g. aws_instance" />
          </div>
          <div className={styles.paramField}>
            <div className={styles.paramLabel}>Attribute</div>
            <input className={styles.input} value={params.attribute ?? ''} onChange={e => onChange({ ...params, attribute: e.target.value })} placeholder="e.g. instance_type" />
          </div>
          <div className={styles.paramField}>
            <div className={styles.paramLabel}>Expected Value</div>
            <input className={styles.input} value={params.expectedValue ?? ''} onChange={e => onChange({ ...params, expectedValue: e.target.value })} placeholder="e.g. t3.micro" />
          </div>
        </>
      );
    case 'region_restriction':
      return (
        <div className={styles.paramField}>
          <div className={styles.paramLabel}>Allowed Regions</div>
          <TagListInput items={params.allowedRegions ?? []} onChange={v => onChange({ ...params, allowedRegions: v })} placeholder="e.g. us-east-1" />
        </div>
      );
    default:
      return null;
  }
};

// ─── Rule Builder ───
const RuleBuilder: React.FC<{ rules: RuleForm[]; onChange: (rules: RuleForm[]) => void }> = ({ rules, onChange }) => {
  const updateRule = (idx: number, patch: Partial<RuleForm>) => {
    const updated = rules.map((r, i) => i === idx ? { ...r, ...patch } : r);
    onChange(updated);
  };
  const removeRule = (idx: number) => onChange(rules.filter((_, i) => i !== idx));
  const addRule = () => onChange([...rules, { name: '', description: '', severity: 'Advisory', conditionType: 'resource_count_limit', conditionParams: defaultParams('resource_count_limit') }]);

  return (
    <div className={styles.rulesSection}>
      <div className={styles.rulesSectionTitle}>Rules ({rules.length})</div>
      {rules.map((rule, idx) => (
        <div key={idx} className={styles.ruleCard}>
          <div className={styles.ruleHeader}>
            <span className={styles.ruleNum}>Rule {idx + 1}</span>
            <button type="button" className={styles.ruleRemove} onClick={() => removeRule(idx)}>✕ Remove</button>
          </div>
          <div className={styles.ruleGrid}>
            <div className={styles.field}>
              <label className={styles.label}>Name</label>
              <input className={styles.input} value={rule.name} onChange={e => updateRule(idx, { name: e.target.value })} placeholder="Rule name" />
            </div>
            <div className={styles.field}>
              <label className={styles.label}>Severity</label>
              <select className={`${styles.input} ${styles.select}`} value={rule.severity} onChange={e => updateRule(idx, { severity: e.target.value })}>
                {SEVERITIES.map(s => <option key={s.value} value={s.value}>{s.label}</option>)}
              </select>
            </div>
            <div className={`${styles.field} ${styles.ruleFullWidth}`}>
              <label className={styles.label}>Condition Type</label>
              <select className={`${styles.input} ${styles.select}`} value={rule.conditionType} onChange={e => {
                const ct = e.target.value;
                updateRule(idx, { conditionType: ct, conditionParams: defaultParams(ct) });
              }}>
                {CONDITION_TYPES.map(c => <option key={c.value} value={c.value}>{c.label} — {c.desc}</option>)}
              </select>
            </div>
            <div className={`${styles.field} ${styles.ruleFullWidth}`}>
              <label className={styles.label}>Description</label>
              <input className={styles.input} value={rule.description} onChange={e => updateRule(idx, { description: e.target.value })} placeholder="Optional description" />
            </div>
            <div className={`${styles.field} ${styles.ruleFullWidth}`}>
              <ConditionParamsEditor conditionType={rule.conditionType} params={rule.conditionParams} onChange={p => updateRule(idx, { conditionParams: p })} />
            </div>
          </div>
        </div>
      ))}
      <button type="button" className={styles.addRuleBtn} onClick={addRule}>+ Add Rule</button>
    </div>
  );
};

// ─── Policy Set Form Modal ───
const PolicySetFormModal: React.FC<{
  editingSet: PolicySetDto | null;
  onClose: () => void;
  onSaved: () => void;
}> = ({ editingSet, onClose, onSaved }) => {
  const orgId = getOrgId();
  const [name, setName] = useState(editingSet?.name ?? '');
  const [description, setDescription] = useState(editingSet?.description ?? '');
  const [scopeType, setScopeType] = useState<string>(editingSet?.scopeType ?? 'Organization');
  const [workspaceIds, setWorkspaceIds] = useState<string[]>(editingSet?.workspaceIds ?? []);
  const [rules, setRules] = useState<RuleForm[]>(
    editingSet?.rules.map(r => ({
      name: r.name,
      description: r.description ?? '',
      severity: r.severity,
      conditionType: r.conditionType,
      conditionParams: r.conditionParams,
    })) ?? [{ name: '', description: '', severity: 'Advisory', conditionType: 'resource_count_limit', conditionParams: defaultParams('resource_count_limit') }]
  );
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const { data: workspaces } = useQuery({ queryKey: ['workspaces'], queryFn: () => listWorkspaces() });

  const handleSave = async () => {
    if (!name.trim()) { setError('Name is required'); return; }
    if (rules.length === 0) { setError('At least one rule is required'); return; }
    if (rules.some(r => !r.name.trim())) { setError('All rules must have a name'); return; }
    setSaving(true); setError(null);
    try {
      const payload = {
        name: name.trim(),
        description: description.trim() || undefined,
        organizationId: orgId,
        scopeType,
        workspaceIds: scopeType === 'Workspace' ? workspaceIds : undefined,
        rules: rules.map(r => ({
          name: r.name.trim(),
          description: r.description.trim() || undefined,
          severity: r.severity,
          conditionType: r.conditionType,
          conditionParams: r.conditionParams,
        })),
      };
      if (editingSet) {
        await updatePolicySet(editingSet.id, payload);
      } else {
        await createPolicySet(payload);
      }
      onSaved();
    } catch (err: any) {
      setError(err?.message ?? 'Failed to save');
    }
    setSaving(false);
  };

  const toggleWorkspace = (wsId: string) => {
    setWorkspaceIds(prev => prev.includes(wsId) ? prev.filter(id => id !== wsId) : [...prev, wsId]);
  };

  return (
    <div className={styles.overlay} onClick={e => { if (e.target === e.currentTarget) onClose(); }}>
      <div className={styles.modal}>
        <div className={styles.modalHeader}>
          <span className={styles.modalTitle}>{editingSet ? 'Edit Policy Set' : 'Create Policy Set'}</span>
          <button className={styles.modalClose} onClick={onClose}>×</button>
        </div>
        <div className={styles.modalBody}>
          <div className={styles.field}>
            <label className={styles.label}>Name</label>
            <input className={styles.input} value={name} onChange={e => setName(e.target.value)} placeholder="Policy set name" />
          </div>
          <div className={styles.field}>
            <label className={styles.label}>Description</label>
            <textarea className={`${styles.input} ${styles.textarea}`} value={description} onChange={e => setDescription(e.target.value)} placeholder="Optional description" />
          </div>
          <div className={styles.field}>
            <label className={styles.label}>Scope</label>
            <div className={styles.radioGroup}>
              <label className={styles.radioLabel}>
                <input type="radio" name="scope" value="Organization" checked={scopeType === 'Organization'} onChange={() => setScopeType('Organization')} />
                Organization (applies to all workspaces)
              </label>
              <label className={styles.radioLabel}>
                <input type="radio" name="scope" value="Workspace" checked={scopeType === 'Workspace'} onChange={() => setScopeType('Workspace')} />
                Workspace (select specific workspaces)
              </label>
            </div>
          </div>
          {scopeType === 'Workspace' && (
            <div className={styles.field}>
              <label className={styles.label}>Assigned Workspaces</label>
              <div className={styles.wsPicker}>
                {workspaceIds.map(id => {
                  const ws = workspaces?.find(w => w.id === id);
                  return (
                    <span key={id} className={styles.wsChip}>
                      {ws?.name ?? id.slice(0, 8)}
                      <button type="button" className={styles.wsChipRemove} onClick={() => toggleWorkspace(id)}>×</button>
                    </span>
                  );
                })}
              </div>
              {workspaces && workspaces.filter(w => !workspaceIds.includes(w.id)).length > 0 && (
                <select className={`${styles.input} ${styles.select}`} value="" onChange={e => { if (e.target.value) toggleWorkspace(e.target.value); }}>
                  <option value="">Add workspace...</option>
                  {workspaces.filter(w => !workspaceIds.includes(w.id)).map(w => (
                    <option key={w.id} value={w.id}>{w.name}</option>
                  ))}
                </select>
              )}
            </div>
          )}
          <RuleBuilder rules={rules} onChange={setRules} />
          {error && <div className={styles.error}>⚠ {error}</div>}
        </div>
        <div className={styles.modalFooter}>
          <button className={styles.cancelBtn} onClick={onClose}>Cancel</button>
          <button className={styles.saveBtn} disabled={saving} onClick={handleSave}>
            {saving ? 'Saving...' : editingSet ? 'Update' : 'Create'}
          </button>
        </div>
      </div>
    </div>
  );
};

// ─── Dry Run Modal ───
const PolicyDryRunModal: React.FC<{ policySetId: string; policySetName: string; onClose: () => void }> = ({ policySetId, policySetName, onClose }) => {
  const [selectedRunId, setSelectedRunId] = useState('');
  const [result, setResult] = useState<DryRunResultDto | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const { data: runs } = useQuery({
    queryKey: ['runs-for-dryrun'],
    queryFn: () => listRuns(),
  });

  const recentRuns = (runs ?? []).filter(r => r.status === 'Success' || r.status === 'Failed').slice(0, 20);

  const runDryRun = async () => {
    if (!selectedRunId) return;
    setLoading(true); setError(null); setResult(null);
    try {
      const res = await dryRunPolicySet(policySetId, selectedRunId);
      setResult(res);
    } catch (err: any) {
      setError(err?.message ?? 'Dry run failed');
    }
    setLoading(false);
  };

  return (
    <div className={styles.overlay} onClick={e => { if (e.target === e.currentTarget) onClose(); }}>
      <div className={styles.modal}>
        <div className={styles.modalHeader}>
          <span className={styles.modalTitle}>Dry Run: {policySetName}</span>
          <button className={styles.modalClose} onClick={onClose}>×</button>
        </div>
        <div className={styles.modalBody}>
          <div className={styles.field}>
            <label className={styles.label}>Select a completed run to test against</label>
            <select className={`${styles.input} ${styles.select}`} value={selectedRunId} onChange={e => setSelectedRunId(e.target.value)}>
              <option value="">Choose a run...</option>
              {recentRuns.map(r => (
                <option key={r.id} value={r.id}>
                  {r.id.slice(0, 8)} — {r.status} — {new Date(r.createdAt).toLocaleDateString()}
                </option>
              ))}
            </select>
          </div>
          <button className={styles.saveBtn} disabled={!selectedRunId || loading} onClick={runDryRun}>
            {loading ? 'Running...' : 'Run Test'}
          </button>
          {error && <div className={styles.error}>⚠ {error}</div>}
          {result && (
            <div className={styles.dryRunResults}>
              <div className={styles.dryRunSummary}>
                <div className={styles.dryRunStat}>
                  <div className={styles.dryRunStatNum} style={{ color: 'var(--color-success)' }}>{result.passed}</div>
                  <div className={styles.dryRunStatLabel}>Passed</div>
                </div>
                <div className={styles.dryRunStat}>
                  <div className={styles.dryRunStatNum} style={{ color: 'var(--color-info)' }}>{result.advisoryFailed}</div>
                  <div className={styles.dryRunStatLabel}>Advisory</div>
                </div>
                <div className={styles.dryRunStat}>
                  <div className={styles.dryRunStatNum} style={{ color: 'var(--color-warning)' }}>{result.softMandatoryFailed}</div>
                  <div className={styles.dryRunStatLabel}>Soft Mandatory</div>
                </div>
                <div className={styles.dryRunStat}>
                  <div className={styles.dryRunStatNum} style={{ color: 'var(--color-error)' }}>{result.hardMandatoryFailed}</div>
                  <div className={styles.dryRunStatLabel}>Hard Mandatory</div>
                </div>
              </div>
              {result.ruleEvaluations.map((re, i) => (
                <React.Fragment key={i}>
                  <div className={styles.dryRunRule}>
                    <span>{re.passed ? '✓' : '✕'}</span>
                    <span className={re.passed ? styles.dryRunPass : styles.dryRunFail} style={{ fontWeight: 600 }}>{re.ruleName}</span>
                    <span className={`${styles.badge} ${sevClass(re.severity)}`}>{re.severity}</span>
                  </div>
                  {!re.passed && re.violationDescription && (
                    <div className={styles.dryRunViolation}>
                      {re.violationResource && <span>{re.violationResource}: </span>}
                      {re.violationDescription}
                    </div>
                  )}
                </React.Fragment>
              ))}
            </div>
          )}
        </div>
        <div className={styles.modalFooter}>
          <button className={styles.cancelBtn} onClick={onClose}>Close</button>
        </div>
      </div>
    </div>
  );
};

// ─── Main Page ───
const PolicySetsPage: React.FC = () => {
  const orgId = getOrgId();
  const queryClient = useQueryClient();
  const [showForm, setShowForm] = useState(false);
  const [editingSet, setEditingSet] = useState<PolicySetDto | null>(null);
  const [dryRunSet, setDryRunSet] = useState<{ id: string; name: string } | null>(null);
  const [deleteConfirm, setDeleteConfirm] = useState<string | null>(null);

  const { data: policySets, isLoading, error } = useQuery({
    queryKey: ['policy-sets', orgId],
    queryFn: () => listPolicySets(orgId),
    enabled: !!orgId,
  });

  const deleteMutation = useMutation({
    mutationFn: (id: string) => deletePolicySet(id),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['policy-sets'] });
      setDeleteConfirm(null);
    },
  });

  const handleEdit = (ps: PolicySetDto) => { setEditingSet(ps); setShowForm(true); };
  const handleCreate = () => { setEditingSet(null); setShowForm(true); };
  const handleSaved = () => {
    setShowForm(false); setEditingSet(null);
    queryClient.invalidateQueries({ queryKey: ['policy-sets'] });
  };

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <h1 className={styles.title}>Policy Sets</h1>
        <button className={styles.createBtn} onClick={handleCreate}>+ Create Policy Set</button>
      </div>

      {isLoading && <div className={styles.loading}>Loading policy sets...</div>}
      {error && <div className={styles.error}>Failed to load policy sets</div>}

      {policySets && policySets.length === 0 && (
        <div className={styles.empty}>
          <p>No policy sets yet. Create one to enforce governance rules on your Terraform runs.</p>
        </div>
      )}

      {policySets && policySets.length > 0 && (
        <table className={styles.table}>
          <thead>
            <tr>
              <th>Name</th>
              <th>Scope</th>
              <th>Rules</th>
              <th>Enabled</th>
              <th>Updated</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            {policySets.map(ps => (
              <tr key={ps.id}>
                <td>
                  <div className={styles.nameCell}>{ps.name}</div>
                  {ps.description && <div className={styles.desc}>{ps.description}</div>}
                </td>
                <td>
                  <span className={`${styles.badge} ${ps.scopeType === 'Organization' ? styles.badgeOrg : styles.badgeWs}`}>
                    {ps.scopeType === 'Organization' ? '🏛 Org' : `⊞ ${ps.workspaceIds.length} workspace${ps.workspaceIds.length !== 1 ? 's' : ''}`}
                  </span>
                </td>
                <td>{ps.rules.length} rule{ps.rules.length !== 1 ? 's' : ''}</td>
                <td>
                  <span className={`${styles.enabledDot} ${ps.isEnabled ? styles.enabledDotOn : styles.enabledDotOff}`} />
                </td>
                <td>{new Date(ps.updatedAt).toLocaleDateString()}</td>
                <td>
                  <div className={styles.actions}>
                    <button className={styles.iconBtn} onClick={() => handleEdit(ps)} title="Edit">✏️</button>
                    <button className={styles.iconBtn} onClick={() => setDryRunSet({ id: ps.id, name: ps.name })} title="Test">🧪</button>
                    {deleteConfirm === ps.id ? (
                      <>
                        <button className={`${styles.iconBtn} ${styles.iconBtnDanger}`} onClick={() => deleteMutation.mutate(ps.id)}>Confirm</button>
                        <button className={styles.iconBtn} onClick={() => setDeleteConfirm(null)}>Cancel</button>
                      </>
                    ) : (
                      <button className={`${styles.iconBtn} ${styles.iconBtnDanger}`} onClick={() => setDeleteConfirm(ps.id)} title="Delete">🗑️</button>
                    )}
                  </div>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      {showForm && <PolicySetFormModal editingSet={editingSet} onClose={() => { setShowForm(false); setEditingSet(null); }} onSaved={handleSaved} />}
      {dryRunSet && <PolicyDryRunModal policySetId={dryRunSet.id} policySetName={dryRunSet.name} onClose={() => setDryRunSet(null)} />}
    </div>
  );
};

export default PolicySetsPage;
