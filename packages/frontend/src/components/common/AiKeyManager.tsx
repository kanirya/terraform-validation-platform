import React, { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { saveAiApiKey, deleteAiApiKey, listAiKeys, MODEL_PROVIDER_CATALOG, type AiKeyScope, type AiKeyStatus } from '../../api/ai';
import Button from './Button';
import styles from './AiKeyManager.module.css';

export interface AiKeyManagerProps {
  /** Where the entered keys are stored: 'organization' (the company key, admin only) or 'personal' (per-user). */
  scope: AiKeyScope;
  /** When false, only the saved/not-set status is shown (e.g. non-admins viewing the company key). Defaults to true. */
  editable?: boolean;
}

type SaveState =
  | { status: 'idle' }
  | { status: 'saving' }
  | { status: 'removing' }
  | { status: 'valid' }
  | { status: 'removed' }
  | { status: 'invalid' }
  | { status: 'error'; message: string };

/**
 * One row per AI Model_Provider from MODEL_PROVIDER_CATALOG showing whether a key is saved
 * (GET /api/v1/ai/keys, metadata only: the key itself is never sent back). When editable, each
 * row can save or replace the key (PUT /api/v1/ai/keys, which validates it with the provider first)
 * and remove a saved key (DELETE /api/v1/ai/keys/{provider}).
 */
const AiKeyManager: React.FC<AiKeyManagerProps> = ({ scope, editable = true }) => {
  const queryClient = useQueryClient();
  const keys = useQuery({ queryKey: ['ai-keys', scope], queryFn: () => listAiKeys(scope) });
  const saved = new Map<string, AiKeyStatus>((keys.data ?? []).map(k => [k.providerId, k]));
  const [values, setValues] = useState<Record<string, string>>({});
  const [states, setStates] = useState<Record<string, SaveState>>({});

  const setState = (providerId: string, state: SaveState) => setStates(prev => ({ ...prev, [providerId]: state }));

  const setValue = (providerId: string, value: string) => {
    setValues(prev => ({ ...prev, [providerId]: value }));
    // Clear any prior feedback once the user edits the field again.
    setStates(prev => (prev[providerId] ? { ...prev, [providerId]: { status: 'idle' } } : prev));
  };

  const refresh = () => {
    queryClient.invalidateQueries({ queryKey: ['ai-keys', scope] });
    // The agent tab shows which key is in use.
    queryClient.invalidateQueries({ queryKey: ['agent-status'] });
  };

  const handleSave = async (providerId: string) => {
    const apiKey = (values[providerId] ?? '').trim();
    if (!apiKey) return;
    setState(providerId, { status: 'saving' });
    try {
      const result = await saveAiApiKey(providerId, apiKey, scope);
      if (result.valid) {
        setState(providerId, { status: 'valid' });
        // Clear the visible key on success so it is not left in the field.
        setValues(prev => ({ ...prev, [providerId]: '' }));
        refresh();
      } else {
        setState(providerId, { status: 'invalid' });
      }
    } catch (err: any) {
      setState(providerId, { status: 'error', message: err?.message ?? 'Failed to save key' });
    }
  };

  const handleRemove = async (providerId: string, name: string) => {
    if (!window.confirm(`Remove the saved ${name} key?`)) return;
    setState(providerId, { status: 'removing' });
    try {
      await deleteAiApiKey(providerId, scope);
      setState(providerId, { status: 'removed' });
      setValues(prev => ({ ...prev, [providerId]: '' }));
      refresh();
    } catch (err: any) {
      setState(providerId, { status: 'error', message: err?.message ?? 'Failed to remove key' });
    }
  };

  const renderStatus = (providerId: string) => {
    if (keys.isLoading) return <div className={styles.status}>Checking…</div>;
    const key = saved.get(providerId);
    if (!key) return <div className={styles.status}>Not set</div>;
    return (
      <div className={`${styles.status} ${styles.statusSaved}`}>
        ✓ Saved · updated {new Date(key.updatedAt).toLocaleString()}
      </div>
    );
  };

  const renderFeedback = (providerId: string) => {
    const state = states[providerId];
    if (!state || state.status === 'idle' || state.status === 'saving' || state.status === 'removing') return null;
    if (state.status === 'valid') {
      return <div className={`${styles.feedback} ${styles.feedbackSuccess}`}>✓ Key validated and saved.</div>;
    }
    if (state.status === 'removed') {
      return <div className={`${styles.feedback} ${styles.feedbackSuccess}`}>✓ Key removed.</div>;
    }
    if (state.status === 'invalid') {
      return <div className={`${styles.feedback} ${styles.feedbackError}`}>⚠ Key rejected by the provider. Check the key and try again.</div>;
    }
    return <div className={`${styles.feedback} ${styles.feedbackError}`}>⚠ {state.message}</div>;
  };

  return (
    <div className={styles.list}>
      {MODEL_PROVIDER_CATALOG.map(provider => {
        const state = states[provider.providerId];
        const saving = state?.status === 'saving';
        const removing = state?.status === 'removing';
        const value = values[provider.providerId] ?? '';
        const isSaved = saved.has(provider.providerId);
        return (
          <div key={provider.providerId} className={styles.provider} role="group" aria-label={provider.name}>
            <div className={styles.providerHead}>
              <span className={styles.icon} aria-hidden="true">{provider.icon}</span>
              <div className={styles.providerMeta}>
                <span className={styles.providerName}>{provider.name}</span>
                <span className={styles.providerDesc}>{provider.description}</span>
              </div>
            </div>
            {renderStatus(provider.providerId)}
            {editable && (
              <div className={styles.row}>
                <input
                  className={styles.input}
                  type="password"
                  autoComplete="off"
                  placeholder={isSaved ? `Enter a new ${provider.name} API key to replace it` : `Enter ${provider.name} API key`}
                  value={value}
                  disabled={saving || removing}
                  onChange={e => setValue(provider.providerId, e.target.value)}
                  aria-label={`${provider.name} API key`}
                />
                <Button
                  variant="primary"
                  size="sm"
                  loading={saving}
                  disabled={!value.trim() || removing}
                  onClick={() => handleSave(provider.providerId)}
                >
                  {isSaved ? 'Replace' : 'Save'}
                </Button>
                {isSaved && (
                  <Button
                    variant="danger"
                    size="sm"
                    loading={removing}
                    disabled={saving}
                    onClick={() => handleRemove(provider.providerId, provider.name)}
                    aria-label={`Remove ${provider.name} key`}
                  >
                    Remove
                  </Button>
                )}
              </div>
            )}
            {renderFeedback(provider.providerId)}
          </div>
        );
      })}
    </div>
  );
};

export default AiKeyManager;
