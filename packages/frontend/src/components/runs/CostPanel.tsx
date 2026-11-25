import React from 'react';
import type { CostEstimation } from '../../api/client';
import styles from './CostPanel.module.css';

interface CostPanelProps {
  cost: CostEstimation | undefined;
}

function formatCurrency(amount: number, currency: string): string {
  return new Intl.NumberFormat('en-US', { style: 'currency', currency }).format(amount);
}

const CostPanel: React.FC<CostPanelProps> = ({ cost }) => {
  if (!cost) {
    return (
      <div className={styles.panel}>
        <div className={styles.header}>Cost Estimation</div>
        <div className={styles.empty}>No cost data available.</div>
      </div>
    );
  }

  const deltaClass = cost.totalMonthlyDelta > 0
    ? styles.deltaPositive
    : cost.totalMonthlyDelta < 0
      ? styles.deltaNegative
      : styles.deltaZero;

  return (
    <div className={styles.panel}>
      <div className={styles.header}>
        <span>Cost Estimation</span>
        {cost.costSpikeDetected && (
          <span className={styles.spikeWarning}>⚠ Cost Spike Detected</span>
        )}
      </div>
      <div className={styles.summary}>
        <div className={styles.summaryItem}>
          <span className={styles.summaryLabel}>Monthly Cost</span>
          <span className={styles.summaryValue}>{formatCurrency(cost.totalMonthlyCost, cost.currency)}</span>
        </div>
        <div className={styles.summaryItem}>
          <span className={styles.summaryLabel}>Delta</span>
          <span className={`${styles.summaryValue} ${styles.delta} ${deltaClass}`}>
            {cost.totalMonthlyDelta >= 0 ? '+' : ''}{formatCurrency(cost.totalMonthlyDelta, cost.currency)}
          </span>
        </div>
      </div>
      {cost.resources.length > 0 && (
        <ul className={styles.breakdown}>
          {cost.resources.map((r) => (
            <li key={r.resourceName} className={styles.breakdownItem}>
              <span className={styles.resourceName}>{r.resourceName}</span>
              <span className={styles.resourceCost}>{formatCurrency(r.monthlyCost, cost.currency)}/{r.unit}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
};

export default CostPanel;
