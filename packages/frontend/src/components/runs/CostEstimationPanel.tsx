import { useState, useEffect } from 'react';
import { getRunCostEstimate, type CostEstimateDto, type CostResourceDto } from '../../api/cost';
import styles from './CostEstimationPanel.module.css';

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

/** Format the monthly delta indicator, e.g. "+$47.50/month" or "-$12.00/month" (Requirement 17.2). */
function formatDelta(amount: number, currency = 'USD'): string {
  const sign = amount > 0 ? '+' : amount < 0 ? '-' : '';
  return `${sign}${formatCurrency(Math.abs(amount), currency)}/month`;
}

interface ResourceRow {
  resource: CostResourceDto;
  glyph: string;
  glyphClass: string;
  isModify: boolean;
}

function classifyResource(r: CostResourceDto): ResourceRow {
  const type = (r.deltaType ?? '').toLowerCase();
  if (type === 'create') return { resource: r, glyph: '+', glyphClass: styles.create, isModify: false };
  if (type === 'destroy') return { resource: r, glyph: '−', glyphClass: styles.destroy, isModify: false };
  if (type === 'update') return { resource: r, glyph: '~', glyphClass: styles.update, isModify: true };
  return { resource: r, glyph: '•', glyphClass: styles.noop, isModify: false };
}

/**
 * Cost Estimation panel for the run detail page (Requirement 17.1–17.6, 17.8).
 * Shows the total estimated monthly cost, a delta indicator vs. current state,
 * and an expandable per-resource breakdown with create/destroy/modify styling.
 */
export default function CostEstimationPanel({ runId }: { runId: string }) {
  const [data, setData] = useState<CostEstimateDto | null>(null);
  const [expanded, setExpanded] = useState(false);
  const [loading, setLoading] = useState(true);
  const [notFound, setNotFound] = useState(false);
  const [error, setError] = useState(false);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setNotFound(false);
    setError(false);
    getRunCostEstimate(runId)
      .then((d) => { if (active) setData(d); })
      .catch((err: unknown) => {
        if (!active) return;
        // A 404 means no estimate has been computed for this run.
        if (err instanceof Error && err.message.includes('404')) setNotFound(true);
        else setError(true);
      })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [runId]);

  if (loading) {
    return (
      <section className={styles.panel} aria-busy="true">
        <div className={styles.head}><h3 className={styles.title}>Cost Estimation</h3></div>
        <p className={styles.muted}>Loading cost estimate…</p>
      </section>
    );
  }

  // Unavailable when pricing data was missing, the request failed, or no estimate exists yet (Requirement 17.8).
  const unavailable = notFound || error || !data || data.status === 'unavailable';
  if (unavailable) {
    const reason = data?.reason;
    return (
      <section className={styles.panel}>
        <div className={styles.head}><h3 className={styles.title}>Cost Estimation</h3></div>
        <p className={styles.unavailable}>
          Cost estimation is temporarily unavailable — pricing data could not be retrieved.
          {reason ? <span className={styles.reason}> {reason}</span> : null}
        </p>
      </section>
    );
  }

  const currency = data.currency || 'USD';
  const delta = data.deltaMonthlyCost;
  const deltaClass = delta > 0 ? styles.deltaUp : delta < 0 ? styles.deltaDown : styles.deltaZero;
  const rows = data.resources.map(classifyResource);

  return (
    <section className={styles.panel}>
      <div className={styles.head}>
        <h3 className={styles.title}>Cost Estimation</h3>
      </div>

      <div className={styles.summary}>
        <div className={styles.summaryItem}>
          <span className={styles.summaryLabel}>Total monthly cost</span>
          <span className={styles.total}>{formatCurrency(data.totalMonthlyCost, currency)}</span>
        </div>
        <div className={styles.summaryItem}>
          <span className={styles.summaryLabel}>Change vs. current state</span>
          <span className={`${styles.delta} ${deltaClass}`}>{formatDelta(delta, currency)}</span>
        </div>
      </div>

      {rows.length > 0 && (
        <>
          <button
            type="button"
            className={styles.toggle}
            aria-expanded={expanded}
            onClick={() => setExpanded((e) => !e)}
          >
            {expanded ? '▾ Hide per-resource breakdown' : `▸ Show per-resource breakdown (${rows.length})`}
          </button>

          {expanded && (
            <ul className={styles.breakdown}>
              {rows.map(({ resource: r, glyph, glyphClass, isModify }) => {
                const rDelta = r.monthlyCost - r.previousCost;
                return (
                  <li key={r.address} className={styles.row}>
                    <span className={`${styles.glyph} ${glyphClass}`} aria-hidden="true">{glyph}</span>
                    <span className={styles.addr}>
                      <span className={styles.addrName}>{r.address}</span>
                      <span className={styles.addrType}>{r.resourceType}</span>
                    </span>
                    {isModify ? (
                      /* Modifications: show before/after with the delta (Requirement 17.6). */
                      <span className={styles.modify}>
                        <span className={styles.before}>{formatCurrency(r.previousCost, currency)}</span>
                        <span className={styles.arrow}>→</span>
                        <span className={styles.after}>{formatCurrency(r.monthlyCost, currency)}</span>
                        <span className={`${styles.rowDelta} ${rDelta >= 0 ? styles.deltaUp : styles.deltaDown}`}>
                          ({rDelta >= 0 ? '+' : '-'}{formatCurrency(Math.abs(rDelta), currency)})
                        </span>
                      </span>
                    ) : (
                      <span className={styles.cost}>{formatCurrency(r.monthlyCost, currency)}/month</span>
                    )}
                  </li>
                );
              })}
            </ul>
          )}
        </>
      )}
    </section>
  );
}
