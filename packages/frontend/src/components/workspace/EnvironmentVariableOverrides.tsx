import React, { useState } from 'react';
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import {
  listEnvironmentOverrides,
  createEnvironmentOverride,
  updateEnvironmentOverride,
  deleteEnvironmentOverride,
  ENVIRONMENT_TIERS,
  type EnvOverrideDto,
  type WorkspaceVariableDto,
} from '../../api/client'; // ENVIRONMENT_TIERS is defined in api/workspaces and re-exported via the barrel
import styles from './EnvironmentVariableOverrides.module.css';

interface Props {
  workspaceId: string;
  variables: WorkspaceVariableDto[];
}

const MASK = '••••••••';

/**
 * Multi-column matrix of per-environment variable overrides (Requirements 9.1, 9.3, 9.4).
 * Each row is a workspace variable showing its base value plus an editable cell for every
 * environment tier. Sensitivity is inherited from the base variable and masked (Requirement 9.6);
 * the backend returns sensitive override values pre-masked, so they are shown as a placeholder.
 */
export const EnvironmentVariableOverrides: React.FC<Props> = ({ workspaceId, variables }) => {
  const queryClient = useQueryClient();
  const [editCell, setEditCell] = useState<{ varId: string; tier: string } | null>(null);
  const [editValue, setEditValue] = useState('');
  const [error, setError] = useState<string | null>(null);

  const { data: overrides = [], isLoading } = useQuery({
    queryKey: ['env-overrides', workspaceId],
    queryFn: () => listEnvironmentOverrides(workspaceId),
  });

  const invalidate = () => queryClient.invalidateQueries({ queryKey: ['env-overrides', workspaceId] });

  const saveMutation = useMutation({
    mutationFn: (params: { variableId: string; tier: string; value: string; overrideId?: string }) =>
      params.overrideId
        ? updateEnvironmentOverride(workspaceId, params.variableId, params.overrideId, params.value)
        : createEnvironmentOverride(workspaceId, params.variableId, params.tier, params.value),
    onSuccess: () => {
      setEditCell(null);
      setError(null);
      invalidate();
    },
    onError: (err: any) => setError(cleanError(err?.message)),
  });

  const deleteMutation = useMutation({
    mutationFn: (params: { variableId: string; overrideId: string }) =>
      deleteEnvironmentOverride(workspaceId, params.variableId, params.overrideId),
    onSuccess: () => { setError(null); invalidate(); },
    onError: (err: any) => setError(cleanError(err?.message)),
  });

  const getOverride = (varId: string, tier: string): EnvOverrideDto | undefined =>
    overrides.find((o) => o.workspaceVariableId === varId && o.environmentTier === tier);

  const startEdit = (varId: string, tier: string, override?: EnvOverrideDto) => {
    setError(null);
    setEditCell({ varId, tier });
    // Sensitive values arrive masked, so don't prefill them — an edit replaces the value.
    setEditValue(override && !override.sensitive ? override.value : '');
  };

  const handleSave = (variableId: string, tier: string, override?: EnvOverrideDto) => {
    if (!editValue.trim()) { setError('Value is required'); return; }
    saveMutation.mutate({ variableId, tier, value: editValue, overrideId: override?.id });
  };

  if (variables.length === 0) {
    return (
      <div className={styles.container}>
        <p className={styles.empty}>
          No workspace variables yet. Add a variable first, then define per-environment overrides for it.
        </p>
      </div>
    );
  }

  return (
    <div className={styles.container}>
      <div className={styles.header}>
        <h4 className={styles.title}>Environment Variable Overrides</h4>
        <p className={styles.subtitle}>
          Define tier-specific values that replace the base value when a run executes in that environment.
        </p>
      </div>

      {error && <div className={styles.errorMsg} role="alert">⚠ {error}</div>}

      <div className={styles.tableWrap}>
        <table className={styles.table}>
          <thead>
            <tr>
              <th>Variable</th>
              <th>Base Value</th>
              {ENVIRONMENT_TIERS.map((t) => (
                <th key={t} className={styles.tierHeader}>{t}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {variables.map((v) => (
              <tr key={v.id}>
                <td className={styles.keyCell}>
                  {v.key}
                  {v.sensitive && <span className={styles.sensitiveBadge} title="Sensitive">🔒</span>}
                </td>
                <td className={styles.valueCell}>
                  <code>{v.sensitive ? MASK : v.value}</code>
                </td>
                {ENVIRONMENT_TIERS.map((tier) => {
                  const override = getOverride(v.id, tier);
                  const isEditing = editCell?.varId === v.id && editCell?.tier === tier;

                  if (isEditing) {
                    return (
                      <td key={tier} className={styles.editCell}>
                        <input
                          className={styles.input}
                          value={editValue}
                          onChange={(e) => setEditValue(e.target.value)}
                          placeholder={v.sensitive ? 'Enter new sensitive value' : 'Override value'}
                          type={v.sensitive ? 'password' : 'text'}
                          autoFocus
                          onKeyDown={(e) => {
                            if (e.key === 'Enter') handleSave(v.id, tier, override);
                            if (e.key === 'Escape') setEditCell(null);
                          }}
                        />
                        <div className={styles.editActions}>
                          <button
                            className={styles.saveBtn}
                            onClick={() => handleSave(v.id, tier, override)}
                            disabled={saveMutation.isPending}
                          >
                            Save
                          </button>
                          <button className={styles.cancelBtn} onClick={() => setEditCell(null)}>
                            Cancel
                          </button>
                        </div>
                      </td>
                    );
                  }

                  return (
                    <td key={tier} className={styles.valueCell}>
                      {override ? (
                        <div className={styles.overrideCell}>
                          <code className={styles.overrideValue}>
                            {override.sensitive ? MASK : override.value}
                          </code>
                          <button
                            className={styles.editBtn}
                            title="Edit override"
                            aria-label={`Edit ${tier} override for ${v.key}`}
                            onClick={() => startEdit(v.id, tier, override)}
                          >
                            ✎
                          </button>
                          <button
                            className={styles.deleteBtn}
                            title="Delete override"
                            aria-label={`Delete ${tier} override for ${v.key}`}
                            onClick={() => deleteMutation.mutate({ variableId: v.id, overrideId: override.id })}
                            disabled={deleteMutation.isPending}
                          >
                            ✕
                          </button>
                        </div>
                      ) : (
                        <button
                          className={styles.addBtn}
                          onClick={() => startEdit(v.id, tier)}
                          aria-label={`Add ${tier} override for ${v.key}`}
                        >
                          + Add
                        </button>
                      )}
                    </td>
                  );
                })}
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {isLoading && <p className={styles.loading}>Loading overrides…</p>}
    </div>
  );
};

/** Strips the "API 400: {json}" envelope from fetchApi errors to a readable message. */
function cleanError(message?: string): string {
  if (!message) return 'Something went wrong';
  const match = message.match(/"message"\s*:\s*"([^"]+)"/);
  if (match) return match[1];
  return message.replace(/^API \d+:\s*/, '');
}

export default EnvironmentVariableOverrides;
