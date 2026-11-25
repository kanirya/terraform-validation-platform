import React from 'react';

const ENVIRONMENTS = ['dev', 'qa', 'staging', 'prod'] as const;

const ENV_COLORS: Record<string, string> = {
  dev: '#3b82f6',
  qa: '#8b5cf6',
  staging: '#f59e0b',
  prod: '#ef4444',
};

interface Props {
  selected: string;
  onChange: (env: string) => void;
}

export default function EnvironmentSelector({ selected, onChange }: Props) {
  return (
    <div className="env-selector">
      {ENVIRONMENTS.map((env) => (
        <button
          key={env}
          className={`env-btn ${selected === env ? 'env-btn-active' : ''}`}
          style={{
            borderColor: selected === env ? ENV_COLORS[env] : 'var(--color-border)',
            color: selected === env ? '#fff' : 'var(--color-text)',
            backgroundColor: selected === env ? ENV_COLORS[env] : 'transparent',
          }}
          onClick={() => onChange(env)}
        >
          {env}
        </button>
      ))}
    </div>
  );
}
