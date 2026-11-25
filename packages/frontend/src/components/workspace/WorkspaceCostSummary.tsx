import { useEffect, useState } from 'react';
import { getWorkspaceCostHistory, type CostHistoryEntryDto } from '../../api/cost';
import styles from './WorkspaceCostSummary.module.css';

function formatCurrency(amount: number, currency = 'USD'): string {
  try {
    return new Intl.NumberFormat('en-US', {
      style: 'currency',
      currency,
      minimumFractionDigits: 2,
      maximumFractionDigits: 2,
    }).format(amount);
  } catch {
    return `$${amount.toFixed(2)}`;
  }
}

/**
 * Workspace overview cost summary (Requirement 17.7).
 * Shows the current total estimated monthly cost for the workspace, derived from
 * the most recent available cost estimate. Falls back to an "unavailable" message
 * when no pricing data exists yet.
 */
export default function WorkspaceCostSummary({ workspaceId }: { workspaceId: string }) {
  const [latest, setLatest] = useState<CostHistoryEntryDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [unavailable, setUnavailable] = useState(false);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setUnavailable(false);
    getWorkspaceCostHistory(workspaceId)
      .then((res) => {
        if (!active) return;
        const available = res.estimates.find((e) => e.status !== 'unavailable');
        if (available) setLatest(available);
        else setUnavailable(true);
      })
      .catch(() => { if (active) setUnavailable(true); })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [workspaceId]);

  return (
    <div className={styles.card}>
      <h3 className={styles.title}>Estimated Monthly Cost</h3>
      {loading ? (
        <p className={styles.muted}>Loading…</p>
      ) : unavailable || !latest ? (
        <p className={styles.unavailable}>Pricing data unavailable</p>
      ) : (
        <div className={styles.value}>{formatCurrency(latest.totalMonthlyCost)}<span className={styles.per}>/month</span></div>
      )}
    </div>
  );
}
