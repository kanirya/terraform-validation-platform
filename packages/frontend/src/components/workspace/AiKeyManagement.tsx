import React, { useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { saveAiApiKey } from '../../api/client';
import styles from './AiKeyManagement.module.css';

const PROVIDERS = ['claude', 'openai', 'deepseek', 'gemini'];
const LABELS: Record<string, string> = { claude: 'Claude (Anthropic)', openai: 'OpenAI', deepseek: 'DeepSeek', gemini: 'Gemini (Google)' };

interface KeyRowProps {
  provider: string;
  scope: 'personal' | 'organization';
}

const KeyRow: React.FC<KeyRowProps> = ({ provider, scope }) => {
  const [key, setKey] = useState('');
  const [status, setStatus] = useState<'idle' | 'valid' | 'invalid'>('idle');

  const mutation = useMutation({
    mutationFn: () => saveAiApiKey(provider, key, scope),
    onSuccess: (res) => setStatus(res.valid ? 'valid' : 'invalid'),
    onError: () => setStatus('invalid'),
  });

  return (
    <div className={styles.row}>
      <span className={styles.providerName}>{LABELS[provider] || provider}</span>
      <input
        type="password"
        className={styles.keyInput}
        value={key}
        onChange={e => { setKey(e.target.value); setStatus('idle'); }}
        placeholder="Enter API key"
      />
      <button className={styles.saveBtn} onClick={() => mutation.mutate()} disabled={!key || mutation.isPending}>
        {mutation.isPending ? '...' : 'Save'}
      </button>
      {status === 'valid' && <span className={styles.valid}>✓</span>}
      {status === 'invalid' && <span className={styles.invalid}>✗</span>}
    </div>
  );
};

interface AiKeyManagementProps {
  isAdmin?: boolean;
}

const AiKeyManagement: React.FC<AiKeyManagementProps> = ({ isAdmin = false }) => {
  return (
    <div className={styles.container}>
      {isAdmin && (
        <section className={styles.section}>
          <h3 className={styles.sectionTitle}>Organization AI Keys</h3>
          {PROVIDERS.map(p => <KeyRow key={p} provider={p} scope="organization" />)}
        </section>
      )}
      <section className={styles.section}>
        <h3 className={styles.sectionTitle}>Personal AI Keys</h3>
        {PROVIDERS.map(p => <KeyRow key={p} provider={p} scope="personal" />)}
      </section>
    </div>
  );
};

export default AiKeyManagement;
