import React, { useEffect, useMemo, useRef, useState } from 'react';
import { useQuery, useMutation } from '@tanstack/react-query';
import { getAiModels, setAiPreference, MODEL_PROVIDER_CATALOG, type AiModelInfo } from '../../api/client';
import styles from './ModelSelector.module.css';

interface ModelSelectorProps {
  workspaceId: string;
  /** Notified whenever the selected provider changes (e.g. so a chat panel can route to it). */
  onChange?: (providerId: string) => void;
}

interface ProviderOption {
  providerId: string;
  name: string;
  icon: string;
  description: string;
  available: boolean;
  unavailableReason: string;
}

const UNCONFIGURED_TOOLTIP = 'No API key configured. Add an org-level or personal key to enable this provider.';

const storageKey = (workspaceId: string) => `ai_provider_${workspaceId}`;

const ModelSelector: React.FC<ModelSelectorProps> = ({ workspaceId, onChange }) => {
  const [selected, setSelected] = useState<string>(() => localStorage.getItem(storageKey(workspaceId)) || '');
  const [open, setOpen] = useState(false);
  const containerRef = useRef<HTMLDivElement>(null);

  const { data: models = [], isLoading } = useQuery({
    queryKey: ['ai-models'],
    queryFn: getAiModels,
  });

  const mutation = useMutation({
    mutationFn: (providerId: string) => setAiPreference({ provider: providerId, scope: 'workspace', scopeId: workspaceId }),
    onSuccess: (_, providerId) => {
      // Persist as a workspace-level preference for offline/reload continuity (Req 10.4).
      localStorage.setItem(storageKey(workspaceId), providerId);
    },
  });

  // Merge the static catalog (all four known providers with name/icon/description) with the
  // backend availability list, which only contains providers that have a resolvable API key.
  const options: ProviderOption[] = useMemo(() => {
    const availableById = new Map(models.map((m: AiModelInfo) => [m.providerId, m]));
    return MODEL_PROVIDER_CATALOG.map((entry) => {
      const backend = availableById.get(entry.providerId);
      return {
        providerId: entry.providerId,
        name: backend?.displayName || entry.name,
        icon: entry.icon,
        description: entry.description,
        available: !!backend?.isAvailable,
        unavailableReason: backend?.unavailableReason || UNCONFIGURED_TOOLTIP,
      };
    });
  }, [models]);

  const selectedOption = options.find((o) => o.providerId === selected);

  // Close on outside click.
  useEffect(() => {
    if (!open) return;
    const handler = (e: MouseEvent) => {
      if (containerRef.current && !containerRef.current.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener('mousedown', handler);
    return () => document.removeEventListener('mousedown', handler);
  }, [open]);

  const handleSelect = (option: ProviderOption) => {
    if (!option.available) return; // Disabled providers are not selectable (Req 11.7).
    setSelected(option.providerId);
    setOpen(false);
    mutation.mutate(option.providerId);
    onChange?.(option.providerId);
  };

  if (isLoading) return <div className={styles.loading}>Loading models…</div>;

  return (
    <div ref={containerRef} className={styles.container}>
      <span className={styles.label}>AI Model</span>
      <div className={styles.dropdown}>
        <button
          type="button"
          className={styles.trigger}
          onClick={() => setOpen((o) => !o)}
          aria-haspopup="listbox"
          aria-expanded={open}
        >
          {selectedOption ? (
            <span className={styles.triggerLabel}>
              <span className={styles.icon} aria-hidden="true">{selectedOption.icon}</span>
              <span className={styles.triggerName}>{selectedOption.name}</span>
            </span>
          ) : (
            <span className={styles.placeholder}>Select a provider</span>
          )}
          <span className={[styles.arrow, open ? styles.arrowOpen : ''].filter(Boolean).join(' ')} aria-hidden="true">▼</span>
        </button>

        {open && (
          <ul className={styles.menu} role="listbox" aria-label="AI model providers">
            {options.map((option) => (
              <li key={option.providerId} role="none">
                <button
                  type="button"
                  role="option"
                  aria-selected={option.providerId === selected}
                  aria-disabled={!option.available}
                  disabled={!option.available}
                  title={option.available ? option.description : option.unavailableReason}
                  className={[styles.option, !option.available ? styles.optionDisabled : ''].filter(Boolean).join(' ')}
                  onClick={() => handleSelect(option)}
                >
                  <span className={styles.icon} aria-hidden="true">{option.icon}</span>
                  <span className={styles.optionText}>
                    <span className={styles.optionName}>
                      {option.name}
                      {!option.available && <span className={styles.lock} aria-hidden="true"> 🔒</span>}
                      {option.providerId === selected && option.available && <span className={styles.check} aria-hidden="true"> ✓</span>}
                    </span>
                    <span className={styles.optionDesc}>
                      {option.available ? option.description : option.unavailableReason}
                    </span>
                  </span>
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </div>
  );
};

export default ModelSelector;
