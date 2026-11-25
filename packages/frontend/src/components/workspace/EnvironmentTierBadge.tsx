import React from 'react';
import styles from './EnvironmentTierBadge.module.css';

interface Props {
  tier: string;
}

const TIER_CLASS: Record<string, string> = {
  development: styles.development,
  staging: styles.staging,
  production: styles.production,
};

export const EnvironmentTierBadge: React.FC<Props> = ({ tier }) => {
  const cls = TIER_CLASS[tier.toLowerCase()] ?? styles.development;
  return (
    <span className={`${styles.badge} ${cls}`}>
      {tier}
    </span>
  );
};

export default EnvironmentTierBadge;
