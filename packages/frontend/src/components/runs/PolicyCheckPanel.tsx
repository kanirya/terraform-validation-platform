import React, { useState } from 'react';
import { overridePolicy, type PolicyEvaluationDto } from '../../api/client';
import { useOrgRole } from '../../hooks/useOrgRole';
import styles from './PolicyCheckPanel.module.css';

interface PolicyCheckPanelProps {
  evaluation: PolicyEvaluationDto | null;
  runStatus: string;
  onOverrideSuccess?: () => void;
}

function sevBadgeClass(severity: string) {
  if (severity === 'Advisory') return styles.sevAdvisory;
  if (severity === 'SoftMandatory') return styles.sevSoft;
  return styles.sevHard;
}

function overallBadge(status: string) {
  if (status === 'passed') return { cls: styles.summaryPass, label: '✓ All Passed' };
  if (status === 'advisory_failed') return { cls: styles.summaryInfo, label: '⚠ Advisory Warnings' };
  if (status === 'soft_mandatory_failed') return { cls: styles.summaryWarn, label: '⚠ Needs Override' };
  return { cls: styles.summaryFail, label: '✕ Policy Failed' };
}

const PolicyCheckPanel: React.FC<PolicyCheckPanelProps> = ({ evaluation, runStatus, onOverrideSuccess }) => {
  const { isAdmin } = useOrgRole();
  const [expandedGroups, setExpandedGroups] = useState<Set<string>>(new Set());
  const [overriding, setOverriding] = useState(false);
  const [overrideError, setOverrideError] = useState<string | null>(null);

  if (!evaluation) {
    return (
      <div className={styles.panel}>
        <div className={styles.summaryBar}>
          <div className={styles.summaryLeft}>
            <span className={styles.summaryTitle}>Policy Checks</span>
            <span className={`${styles.summaryBadge} ${styles.summaryPass}`}>✓ No policies configured</span>
          </div>
        </div>
      </div>
    );
  }

  const { summary, policySetResults, overrideBy, overrideAt } = evaluation;
  const badge = overallBadge(evaluation.overallStatus);

  const toggleGroup = (id: string) => {
    setExpandedGroups(prev => {
      const next = new Set(prev);
      next.has(id) ? next.delete(id) : next.add(id);
      return next;
    });
  };

  const handleOverride = async () => {
    setOverriding(true); setOverrideError(null);
    try {
      await overridePolicy(evaluation.runId);
      onOverrideSuccess?.();
    } catch (err: any) {
      setOverrideError(err?.message ?? 'Override failed');
    }
    setOverriding(false);
  };

  const showOverrideBtn = (runStatus === 'PolicyOverrideRequired' || runStatus === 'PolicyFailed') && isAdmin && !overrideBy;

  return (
    <div className={styles.panel}>
      {/* Summary bar */}
      <div className={styles.summaryBar}>
        <div className={styles.summaryLeft}>
          <span className={styles.summaryTitle}>Policy Checks</span>
          <span className={`${styles.summaryBadge} ${badge.cls}`}>{badge.label}</span>
        </div>
        <div className={styles.stats}>
          <div className={styles.stat}><span className={styles.statNum} style={{ color: 'var(--color-success)' }}>{summary.passed}</span>passed</div>
          {summary.advisoryFailed > 0 && <div className={styles.stat}><span className={styles.statNum} style={{ color: 'var(--color-info)' }}>{summary.advisoryFailed}</span>advisory</div>}
          {summary.softMandatoryFailed > 0 && <div className={styles.stat}><span className={styles.statNum} style={{ color: 'var(--color-warning)' }}>{summary.softMandatoryFailed}</span>soft</div>}
          {summary.hardMandatoryFailed > 0 && <div className={styles.stat}><span className={styles.statNum} style={{ color: 'var(--color-error)' }}>{summary.hardMandatoryFailed}</span>hard</div>}
        </div>
      </div>

      {/* Override bar */}
      {showOverrideBtn && (
        <div className={styles.overrideBar}>
          <span className={styles.overrideText}>
            {runStatus === 'PolicyFailed' ? 'Hard-mandatory policies failed.' : 'Soft-mandatory policies failed.'} An admin can override to proceed.
          </span>
          <button className={styles.overrideBtn} disabled={overriding} onClick={handleOverride}>
            {overriding ? 'Overriding...' : 'Override & Continue'}
          </button>
        </div>
      )}
      {overrideError && <div style={{ padding: '8px 16px', color: 'var(--color-error)', fontSize: '12px' }}>⚠ {overrideError}</div>}
      {overrideBy && (
        <div className={styles.overrideInfo}>
          ✓ Overridden by {overrideBy} {overrideAt ? `on ${new Date(overrideAt).toLocaleString()}` : ''}
        </div>
      )}

      {/* Policy set groups */}
      {policySetResults.map(group => {
        const isOpen = expandedGroups.has(group.policySetId);
        const passCount = group.rules.filter((r: any) => r.status === 'passed').length;
        const failCount = group.rules.length - passCount;
        return (
          <div key={group.policySetId} className={styles.group}>
            <div className={styles.groupHeader} onClick={() => toggleGroup(group.policySetId)}>
              <span className={styles.groupName}>
                <span className={`${styles.groupToggle} ${isOpen ? styles.groupToggleOpen : ''}`}>▶</span>
                {group.policySetName}
              </span>
              <span className={styles.groupCount}>
                {passCount} passed{failCount > 0 ? `, ${failCount} failed` : ''}
              </span>
            </div>
            {isOpen && group.rules.map((rule: any, i: number) => (
              <React.Fragment key={`${rule.ruleId}-${i}`}>
                <div className={styles.ruleRow}>
                  <span className={`${styles.ruleIcon} ${rule.status === 'passed' ? styles.rulePass : styles.ruleFail}`}>
                    {rule.status === 'passed' ? '✓' : '✕'}
                  </span>
                  <div className={styles.ruleInfo}>
                    <div className={styles.ruleName}>{rule.ruleName}</div>
                    <div className={styles.ruleCondition}>{rule.conditionType.replace(/_/g, ' ')}</div>
                  </div>
                  <span className={`${styles.sevBadge} ${sevBadgeClass(rule.severity)}`}>{rule.severity}</span>
                </div>
                {rule.status !== 'passed' && rule.violationDetails && (
                  <div className={styles.violation}>
                    {rule.violationDetails.resource && <strong>{rule.violationDetails.resource}: </strong>}
                    {rule.violationDetails.description}
                  </div>
                )}
              </React.Fragment>
            ))}
          </div>
        );
      })}

      {policySetResults.length === 0 && (
        <div className={styles.empty}>No policy rules were evaluated for this run.</div>
      )}
    </div>
  );
};

export default PolicyCheckPanel;
