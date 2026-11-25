import React, { useState } from 'react';
import { saveAiApiKey, MODEL_PROVIDER_CATALOG } from '../../api/ai';
import Button from './Button';
import styles from './AiKeyManager.module.css';

export interface AiKeyManagerProps {
  /** Where the entered keys are stored: 'organization' (admin, shared) or 'personal' (per-user). */
  scope: 'personal' | 'organization';
  /** When false, inputs are read-only (e.g. non-admin viewing org settings). Defaults to true. */
  editable?: boolean;
}

type SaveState =
  | { status: 'idle' }
  | { status: 'saving' }
  | { status: 'valid' }
  | { status: 'invalid' }
  | { status: 'error'; message: string };

/**
 * Reusable list of AI Model_Provider key inputs. Renders every provider from
 * MODEL_PROVIDER_CATALOG with an API key field and a Save button. On save it calls
 * PUT /api/v1/ai/keys, which validates the key against the provider and returns
 * { valid }, and surfaces success/error feedback per provider (Req 11.1, 11.4, 11.6).
 */
const AiKeyManager: React.FC<AiKeyManagerProps> = ({ scope, editable = true }) => {
  const [values, setValues] = useState<Record<string, string>>({});
  const [states, setStates] = useState<Record<string, SaveState>>({});

  const setValue = (providerId: string, value: string) => {
    setValues(prev => ({ ...prev, [providerId]: value }));
    // Clear any prior feedback once the user edits the field again.
    setStates(prev => (prev[providerId] ? { ...prev, [providerId]: { status: 'idle' } } : prev));
  };

  const handleSave = async (providerId: string) => {
    const apiKey = (values[providerId] ?? '').trim();
    if (!apiKey) return;
    setStates(prev => ({ ...prev, [providerId]: { status: 'saving' } }));
    try {
      const result = await saveAiApiKey(providerId, apiKey, scope);
      if (result.valid) {
        setStates(prev => ({ ...prev, [providerId]: { status: 'valid' } }));
        // Clear the visible key on success so it is not left in the field.
        setValues(prev => ({ ...prev, [providerId]: '' }));
      } else {
        setStates(prev => ({ ...prev, [providerId]: { status: 'invalid' } }));
      }
    } catch (err: any) {
      setStates(prev => ({ ...prev, [providerId]: { status: 'error', message: err?.message ?? 'Failed to save key' } }));
    }
  };

  const renderFeedback = (providerId: string) => {
    const state = states[providerId];
    if (!state || state.status === 'idle' || state.status === 'saving') return null;
    if (state.status === 'valid') {
      return <div className={`${styles.feedback} ${styles.feedbackSuccess}`}>✓ Key validated and saved.</div>;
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
        const value = values[provider.providerId] ?? '';
        return (
          <div key={provider.providerId} className={styles.provider}>
            <div className={styles.providerHead}>
              <span className={styles.icon} aria-hidden="true">{provider.icon}</span>
              <div className={styles.providerMeta}>
                <span className={styles.providerName}>{provider.name}</span>
                <span className={styles.providerDesc}>{provider.description}</span>
              </div>
            </div>
            <div className={styles.row}>
              <input
                className={styles.input}
                type="password"
                autoComplete="off"
                placeholder={editable ? `Enter ${provider.name} API key` : 'Read-only'}
                value={value}
                disabled={!editable || saving}
                onChange={e => setValue(provider.providerId, e.target.value)}
                aria-label={`${provider.name} API key`}
              />
              {editable && (
                <Button
                  variant="primary"
                  size="sm"
                  loading={saving}
                  disabled={!value.trim()}
                  onClick={() => handleSave(provider.providerId)}
                >
                  Save
                </Button>
              )}
            </div>
            {renderFeedback(provider.providerId)}
          </div>
        );
      })}
    </div>
  );
};

export default AiKeyManager;
