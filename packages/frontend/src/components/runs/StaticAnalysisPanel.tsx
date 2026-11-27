import type { StaticAnalysisData } from '../../api/types';
import styles from './StaticAnalysisPanel.module.css';

interface Props {
  data?: StaticAnalysisData | null;
}

/**
 * TFLint and Checkov results of a run (Requirements 7.3, 7.4, 7.6). When a tool did not run, the
 * reason is shown and the scan is never presented as clean.
 */
export default function StaticAnalysisPanel({ data }: Props) {
  if (!data) return null;
  const notices = data.notices ?? [];
  const lintErrors = data.tflint?.errors ?? [];
  const lintWarnings = data.tflint?.warnings ?? [];
  const failed = data.checkov?.failed ?? [];
  const passedCount = data.checkov?.passed?.length ?? 0;

  const status = data.hasCriticalFindings
    ? { text: 'Critical findings', cls: styles.badgeFail }
    : lintErrors.length + failed.length > 0
      ? { text: `${lintErrors.length + failed.length} finding(s)`, cls: styles.badgeWarn }
      : notices.length > 0
        ? { text: 'Incomplete', cls: styles.badgeWarn }
        : { text: 'Clean', cls: styles.badgePass };

  return (
    <section className={styles.panel} aria-label="Static analysis">
      <div className={styles.header}>
        <span className={styles.title}>Static analysis</span>
        <span className={`${styles.badge} ${status.cls}`}>{status.text}</span>
        <span className={styles.meta}>
          TFLint: {lintErrors.length} error(s), {lintWarnings.length} warning(s) · Checkov: {failed.length} failed, {passedCount} passed
        </span>
      </div>

      {notices.length > 0 && (
        <ul className={styles.notices}>
          {notices.map((n, i) => <li key={i}>{n}</li>)}
        </ul>
      )}

      {(lintErrors.length > 0 || lintWarnings.length > 0) && (
        <table className={styles.table}>
          <thead><tr><th>Severity</th><th>Location</th><th>TFLint finding</th></tr></thead>
          <tbody>
            {[...lintErrors, ...lintWarnings].map((issue, i) => (
              <tr key={`l${i}`}>
                <td>{issue.severity}</td>
                <td><code>{issue.filePath}{issue.line ? `:${issue.line}` : ''}</code></td>
                <td>{issue.description}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      {failed.length > 0 && (
        <table className={styles.table}>
          <thead><tr><th>Severity</th><th>Check</th><th>Resource</th><th>Checkov finding</th></tr></thead>
          <tbody>
            {failed.map((check, i) => (
              <tr key={`c${i}`}>
                <td>{check.severity}</td>
                <td><code>{check.checkId}</code></td>
                <td><code>{check.resource}</code></td>
                <td>{check.description}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
