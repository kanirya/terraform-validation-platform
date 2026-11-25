import React, { useState } from 'react';
import type { RiskClassification } from '../../api/client';
import type { ChangeType } from '../../types';
import styles from './PlanDiffView.module.css';

interface PlanDiffViewProps {
  changes: RiskClassification[];
}

function normalizeChangeType(ct: string): ChangeType {
  const lower = ct.toLowerCase();
  if (lower === 'create' || lower === 'add') return 'create';
  if (lower === 'destroy' || lower === 'delete' || lower === 'remove') return 'destroy';
  return 'update';
}

function diffAttributes(
  before: Record<string, unknown> | undefined,
  after: Record<string, unknown> | undefined,
): { key: string; type: 'added' | 'removed' | 'changed'; oldVal?: string; newVal?: string }[] {
  const result: { key: string; type: 'added' | 'removed' | 'changed'; oldVal?: string; newVal?: string }[] = [];
  const allKeys = new Set([...Object.keys(before ?? {}), ...Object.keys(after ?? {})]);

  for (const key of allKeys) {
    const bv = before?.[key];
    const av = after?.[key];
    if (bv === undefined && av !== undefined) {
      result.push({ key, type: 'added', newVal: String(av) });
    } else if (bv !== undefined && av === undefined) {
      result.push({ key, type: 'removed', oldVal: String(bv) });
    } else if (JSON.stringify(bv) !== JSON.stringify(av)) {
      result.push({ key, type: 'changed', oldVal: String(bv), newVal: String(av) });
    }
  }
  return result;
}

const PlanDiffView: React.FC<PlanDiffViewProps> = ({ changes }) => {
  const [expanded, setExpanded] = useState<Set<string>>(new Set());

  const toggle = (address: string) => {
    setExpanded((prev) => {
      const next = new Set(prev);
      if (next.has(address)) next.delete(address);
      else next.add(address);
      return next;
    });
  };

  return (
    <div className={styles.container}>
      {changes.map((change) => {
        const ct = normalizeChangeType(change.changeType);
        const isOpen = expanded.has(change.address);
        const attrs = diffAttributes(change.before, change.after);

        return (
          <div key={change.address} className={styles.entry}>
            <button
              className={styles.entryHeader}
              onClick={() => toggle(change.address)}
              aria-expanded={isOpen}
            >
              <span className={`${styles.changeIndicator} ${styles[ct]}`} />
              <span className={styles.address}>{change.address}</span>
              <span className={styles.resourceType}>{change.resourceType}</span>
              <span className={`${styles.changeLabel} ${styles[`${ct}Label`]}`}>{ct}</span>
              <span className={`${styles.expandIcon} ${isOpen ? styles.expandIconOpen : ''}`}>▶</span>
            </button>
            {isOpen && attrs.length > 0 && (
              <div className={styles.diff}>
                {attrs.map((attr) => (
                  <div key={attr.key} className={`${styles.diffRow} ${styles[attr.type]}`}>
                    <span className={styles.attrKey}>{attr.key}</span>
                    {attr.type === 'added' && <span className={styles.attrValue}>+ {attr.newVal}</span>}
                    {attr.type === 'removed' && <span className={styles.attrValue}>- {attr.oldVal}</span>}
                    {attr.type === 'changed' && (
                      <span className={styles.attrValue}>{attr.oldVal} → {attr.newVal}</span>
                    )}
                  </div>
                ))}
              </div>
            )}
          </div>
        );
      })}
    </div>
  );
};

export default PlanDiffView;
