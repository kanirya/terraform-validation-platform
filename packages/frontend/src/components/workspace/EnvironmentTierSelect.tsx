import React from 'react';
import { ENVIRONMENT_TIERS } from '../../api/client';
import styles from './EnvironmentTierSelect.module.css';

interface Props {
  value: string;
  onChange: (tier: string) => void;
  id?: string;
  disabled?: boolean;
  className?: string;
  'aria-label'?: string;
}

const TIER_LABELS: Record<string, string> = {
  development: 'Development',
  staging: 'Staging',
  production: 'Production',
};

/**
 * Environment tier selector used in the workspace create and edit forms (Requirement 6.2).
 * Offers exactly the three supported tiers (Requirement 6.1).
 */
export const EnvironmentTierSelect: React.FC<Props> = ({ value, onChange, id, disabled, className, ...rest }) => (
  <select
    id={id}
    className={`${styles.select} ${className ?? ''}`}
    value={value}
    disabled={disabled}
    onChange={(e) => onChange(e.target.value)}
    aria-label={rest['aria-label'] ?? 'Environment tier'}
  >
    {ENVIRONMENT_TIERS.map((tier) => (
      <option key={tier} value={tier}>{TIER_LABELS[tier]}</option>
    ))}
  </select>
);

export default EnvironmentTierSelect;
