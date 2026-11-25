import React, { useEffect, useState } from 'react';
import {
  getRun,
  subscribeToRunEvents,
  sanitize,
  type Run,
  type RiskClassification,
  type PolicyViolation,
  type ExecutionLogEntry,
  type CostEstimation,
} from '../api/client';

// --- PlanSummary card ---
function PlanSummaryCard(props: { summary: { creates: number; updates: number; destroys: number } }) {
  const { creates, updates, destroys } = props.summary;
  return (
    <div className="card">
      <h3>Plan Summary</h3>
      <div className="plan-summary-grid">
        <div className="plan-stat">
          <span className="plan-stat-value" style={{ color: 'var(--color-success)' }}>+{creates}</span>
          <span className="plan-stat-label">Create</span>
        </div>
        <div className="plan-stat">
          <span className="plan-stat-value" style={{ color: 'var(--color-warning)' }}>~{updates}</span>
          <span className="plan-stat-label">Update</span>
        </div>
        <div className="plan-stat">
          <span className="plan-stat-value" style={{ color: 'var(--color-error)' }}>-{destroys}</span>
          <span className="plan-stat-label">Destroy</span>
        </div>
      </div>
    </div>
  );
}

// --- RiskBadges ---
function riskColor(level: string): string {
  switch (level) {
    case 'High': return 'var(--color-error)';
    case 'Medium': return 'var(--color-warning)';
    case 'Low': return 'var(--color-success)';
    default: return 'var(--color-border)';
  }
}

function RiskBadges(props: { items: RiskClassification[] }) {
  if (!props.items.length) return null;
  return (
    <div className="card">
      <h3>Risk Classifications</h3>
      <div className="risk-list">
        {props.items.map((r, i) => (
          <div key={i} className="risk-item">
            <span className="risk-badge" style={{ backgroundColor: riskColor(r.riskLevel) }}>
              {r.riskLevel}
            </span>
            <span className="risk-address">{sanitize(r.address)}</span>
            <span className="risk-type">{r.changeType}</span>
          </div>
        ))}
      </div>
    </div>
  );
}

// --- DiffView ---
function DiffView(props: { items: RiskClassification[] }) {
  const [expanded, setExpanded] = useState<Record<number, boolean>>({});
  if (!props.items.length) return null;

  const toggle = (idx: number) => setExpanded((prev) => ({ ...prev, [idx]: !prev[idx] }));

  return (
    <div className="card">
      <h3>Diff View</h3>
      {props.items.map((r, i) => (
        <div key={i} className="diff-section">
          <button className="diff-toggle" onClick={() => toggle(i)}>
            {expanded[i] ? '▼' : '▶'} {sanitize(r.address)} ({r.changeType})
          </button>
          {expanded[i] && (
            <div className="diff-content">
              {r.before && (
                <div className="diff-before">
                  <strong>Before:</strong>
                  <pre>{sanitize(JSON.stringify(r.before, null, 2))}</pre>
                </div>
              )}
              {r.after && (
                <div className="diff-after">
                  <strong>After:</strong>
                  <pre>{sanitize(JSON.stringify(r.after, null, 2))}</pre>
                </div>
              )}
            </div>
          )}
        </div>
      ))}
    </div>
  );
}

// --- PolicyViolations panel ---
function PolicyViolationsPanel(props: { violations: PolicyViolation[] }) {
  if (!props.violations.length) return null;
  return (
    <div className="card">
      <h3>Policy Violations</h3>
      <table className="run-table">
        <thead>
          <tr><th>Rule</th><th>Resource</th><th>Description</th></tr>
        </thead>
        <tbody>
          {props.violations.map((v, i) => (
            <tr key={i}>
              <td>{sanitize(v.ruleName)}</td>
              <td>{sanitize(v.resource)}</td>
              <td>{sanitize(v.description)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

// --- CostEstimation panel ---
function CostEstimationPanel(props: { cost: CostEstimation }) {
  const c = props.cost;
  return (
    <div className="card">
      <h3>Cost Estimation</h3>
      <p>Total Monthly: <strong>{c.currency} {c.totalMonthlyCost.toFixed(2)}</strong></p>
      <p>Monthly Delta: <strong>{c.totalMonthlyDelta >= 0 ? '+' : ''}{c.totalMonthlyDelta.toFixed(2)}</strong></p>
      {c.costSpikeDetected && <p className="error-text">⚠ Cost spike detected!</p>}
      {c.resources.length > 0 && (
        <table className="run-table">
          <thead><tr><th>Resource</th><th>Monthly</th><th>Delta</th></tr></thead>
          <tbody>
            {c.resources.map((r, i) => (
              <tr key={i}>
                <td>{sanitize(r.resourceName)}</td>
                <td>{r.monthlyCost.toFixed(2)}</td>
                <td>{r.monthlyDelta >= 0 ? '+' : ''}{r.monthlyDelta.toFixed(2)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}

// --- ExecutionLog panel ---
function ExecutionLog(props: { logs: ExecutionLogEntry[] }) {
  if (!props.logs.length) return null;
  return (
    <div className="card">
      <h3>Execution Log</h3>
      <div className="execution-log">
        {props.logs.map((entry, i) => (
          <div key={i} className="log-entry">
            <span className="log-time">{new Date(entry.timestamp).toLocaleTimeString()}</span>
            <span className="log-stage">[{entry.stage}]</span>
            <span className="log-msg">{sanitize(entry.message)}</span>
          </div>
        ))}
      </div>
    </div>
  );
}

// --- RunDetails page ---
export default function RunDetails(props: { runId: string; onBack: () => void }) {
  const [run, setRun] = useState<Run | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setLoading(true);
    getRun(props.runId)
      .then(setRun)
      .catch((e) => setError(e.message))
      .finally(() => setLoading(false));
  }, [props.runId]);

  // SSE for real-time status updates
  useEffect(() => {
    if (!run || (run.status !== 'Queued' && run.status !== 'Running')) return;

    const es = subscribeToRunEvents(props.runId, () => {
      // Refresh run data on each event
      getRun(props.runId).then(setRun).catch(() => {});
    });

    return () => es.close();
  }, [props.runId, run?.status]);

  if (loading) return <p>Loading...</p>;
  if (error) return <p className="error-text">{error}</p>;
  if (!run) return <p>Run not found.</p>;

  const report = run.report;

  return (
    <div className="page">
      <button className="back-btn" onClick={props.onBack}>← Back</button>
      <h2>Run {run.id.slice(0, 8)}</h2>
      <div className="run-meta">
        <span>Environment: <strong>{run.environment}</strong></span>
        <span>Status: <strong>{run.status}</strong></span>
        <span>Stage: <strong>{run.currentStage}</strong></span>
        {run.durationMs != null && <span>Duration: {(run.durationMs / 1000).toFixed(1)}s</span>}
      </div>

      {report?.planSummary && <PlanSummaryCard summary={report.planSummary} />}
      {report?.riskClassifications && <DiffView items={report.riskClassifications} />}
      {report?.riskClassifications && <RiskBadges items={report.riskClassifications} />}
      {report?.policyViolations && <PolicyViolationsPanel violations={report.policyViolations} />}
      {report?.costEstimation && <CostEstimationPanel cost={report.costEstimation} />}
      {report?.executionLogs && <ExecutionLog logs={report.executionLogs} />}
    </div>
  );
}
