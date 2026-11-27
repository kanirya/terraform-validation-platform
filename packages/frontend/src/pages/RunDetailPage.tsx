import React, { useState, useEffect, useCallback } from 'react';
import { useParams, Link } from 'react-router-dom';
import { getRun, applyRun, getPolicyResults, discardRun, type Run, type PolicyEvaluationDto } from '../api/client';
import { useRunReport } from '../hooks/useRuns';
import { useSSE } from '../hooks/useSSE';
import SkeletonScreen from '../components/common/SkeletonScreen';
import ResourceSummaryBar from '../components/runs/ResourceSummaryBar';
import PlanDiffView from '../components/runs/PlanDiffView';
import PolicyCheckPanel from '../components/runs/PolicyCheckPanel';
import StaticAnalysisPanel from '../components/runs/StaticAnalysisPanel';
import CostPanel from '../components/runs/CostPanel';
import CostEstimationPanel from '../components/runs/CostEstimationPanel';
import PromotionPanel from '../components/workspace/PromotionPanel';
import StatusBadge from '../components/common/StatusBadge';
import type { RunDisplayStatus } from '../types';
import { useWorkspacePermissions } from '../hooks/useWorkspacePermissions';
import { useOrgRole } from '../hooks/useOrgRole';
import styles from './RunDetailPage.module.css';

function mapRunStatus(status: string): RunDisplayStatus {
  const map: Record<string, RunDisplayStatus> = {
    Running: 'Applying', Success: 'Applied', Failed: 'Errored',
    Cancelled: 'Cancelled', Queued: 'Planning', TimedOut: 'Errored',
    PolicyFailed: 'Policy Failed', PolicyOverrideRequired: 'Needs Override',
  };
  return map[status] ?? 'Planning';
}

function isTerminal(status: string) {
  return ['Success', 'Failed', 'TimedOut', 'Cancelled', 'PolicyFailed', 'PolicyOverrideRequired'].includes(status);
}

function getStageIndex(stage: string): number {
  return { Queued: 0, StaticAnalysis: 1, Init: 2, Validate: 3, Plan: 4, Analysis: 5, Policy: 6, Reporting: 7, Complete: 8 }[stage] ?? 0;
}

// Horizontal pipeline steps
const STEPS = [
  { id: 'plan', label: 'Plan' },
  { id: 'cost', label: 'Cost Estimate' },
  { id: 'policy', label: 'Policy Check' },
  { id: 'confirm', label: 'Confirm' },
  { id: 'apply', label: 'Apply' },
];

function getActiveStep(run: Run | null, applyRequested: boolean): number {
  if (!run) return 0;
  if (run.status === 'Failed' || run.status === 'TimedOut') return 0;
  if (!isTerminal(run.status)) return 0; // still planning
  if (!applyRequested) return 0; // plan done, waiting for confirm
  return 4; // applying
}

/** Parse Terraform errors */
interface ParsedError { severity: 'error' | 'warning'; title: string; file?: string; line?: number; context?: string; detail: string; }

function parseTerraformErrors(raw: string): ParsedError[] {
  const errors: ParsedError[] = [];
  const blocks = raw.split(/(?=(?:Error|Warning):)/g).filter(b => b.trim());
  for (const block of blocks) {
    const severity = block.startsWith('Warning:') ? 'warning' : 'error';
    const titleMatch = block.match(/^(?:Error|Warning):\s*(.+?)(?:\n|$)/);
    const fileLineMatch = block.match(/on\s+([\w./\\-]+(?:\.tf|\.tfvars|\.json))\s+line\s+(\d+)/i);
    const contextMatch = block.match(/in\s+((?:resource|data|module|variable|output|locals|provider)\s+"[^"]*"(?:\s+"[^"]*")?)/i);
    const title = titleMatch ? titleMatch[1].trim() : block.split('\n')[0].replace(/^(?:Error|Warning):\s*/, '').trim();
    const detail = block.split('\n').slice(1).map(l => l.trim()).filter(Boolean).join(' ').replace(/\s+/g, ' ').trim();
    errors.push({ severity, title: title.substring(0, 200), file: fileLineMatch?.[1], line: fileLineMatch ? parseInt(fileLineMatch[2]) : undefined, context: contextMatch?.[1], detail: detail.substring(0, 500) });
  }
  if (errors.length === 0 && raw.trim()) errors.push({ severity: 'error', title: 'Execution Error', detail: raw.substring(0, 500) });
  return errors;
}

/** Parse terraform apply output into structured resource actions */
interface ApplyResource {
  address: string;
  action: 'created' | 'updated' | 'destroyed' | 'creating' | 'error';
  id?: string;
  duration?: string;
  errorMsg?: string;
}

function parseApplyOutput(output: string): { resources: ApplyResource[]; summary?: string; outputs: Record<string, string>; errors: string[] } {
  const resources: ApplyResource[] = [];
  const outputs: Record<string, string> = {};
  const errors: string[] = [];
  let summary: string | undefined;
  let inOutputs = false;

  for (const line of output.split('\n')) {
    const trimmed = line.trim();

    // Resource creation/update/destroy
    const createdMatch = trimmed.match(/^(.+?):\s*Creation complete after\s+(\S+)\s+\[id=(.+?)\]$/);
    if (createdMatch) { resources.push({ address: createdMatch[1], action: 'created', duration: createdMatch[2], id: createdMatch[3] }); continue; }

    const updatedMatch = trimmed.match(/^(.+?):\s*Modifications complete after\s+(\S+)\s+\[id=(.+?)\]$/);
    if (updatedMatch) { resources.push({ address: updatedMatch[1], action: 'updated', duration: updatedMatch[2], id: updatedMatch[3] }); continue; }

    const destroyedMatch = trimmed.match(/^(.+?):\s*Destruction complete after\s+(\S+)$/);
    if (destroyedMatch) { resources.push({ address: destroyedMatch[1], action: 'destroyed', duration: destroyedMatch[2] }); continue; }

    const creatingMatch = trimmed.match(/^(.+?):\s*Creating\.\.\.$/);
    if (creatingMatch) { resources.push({ address: creatingMatch[1], action: 'creating' }); continue; }

    // Summary line
    if (trimmed.startsWith('Apply complete!')) { summary = trimmed; continue; }

    // Outputs section
    if (trimmed === 'Outputs:') { inOutputs = true; continue; }
    if (inOutputs) {
      const outMatch = trimmed.match(/^(\w+)\s*=\s*(.+)$/);
      if (outMatch) { outputs[outMatch[1]] = outMatch[2]; }
    }

    // Errors
    if (trimmed.startsWith('Error:')) { errors.push(trimmed); }
  }

  return { resources, summary, outputs, errors };
}

/** Apply phase — polls for apply status and shows structured + raw output */
const ApplyPhase: React.FC<{ runId: string }> = ({ runId }) => {
  const [status, setStatus] = useState<string>('running');
  const [output, setOutput] = useState<string>('');
  const [error, setError] = useState<string | null>(null);
  const [elapsed, setElapsed] = useState(0);
  const [viewMode, setViewMode] = useState<'structured' | 'raw'>('structured');
  const [stale, setStale] = useState(false);

  useEffect(() => {
    let lastOutput = '';
    let staleCount = 0;
    const poll = async () => {
      try {
        const run = await getRun(runId);
        setStatus(run.applyStatus ?? 'running');
        setOutput(run.applyOutput ?? '');
        if (run.applyError) setError(run.applyError);
        // Detect stale — no output change for 5+ polls (15s)
        if (run.applyOutput === lastOutput && run.applyStatus === 'running') {
          staleCount++;
          if (staleCount >= 40) setStale(true); // ~2 minutes with no change
        } else {
          staleCount = 0;
          setStale(false);
        }
        lastOutput = run.applyOutput ?? '';
      } catch { }
    };
    poll();
    const interval = setInterval(() => { if (status === 'running') poll(); }, 3000);
    return () => clearInterval(interval);
  }, [runId, status]);

  useEffect(() => {
    if (status !== 'running') return;
    const t = setInterval(() => setElapsed(e => e + 1), 1000);
    return () => clearInterval(t);
  }, [status]);

  const parsed = output ? parseApplyOutput(output) : { resources: [], outputs: {}, errors: [] };
  const created = parsed.resources.filter(r => r.action === 'created').length;
  const updated = parsed.resources.filter(r => r.action === 'updated').length;
  const destroyed = parsed.resources.filter(r => r.action === 'destroyed').length;

  return (
    <div className={styles.applySection}>
      <div className={styles.applyCard}>
        <div className={styles.applyHeader}>
          <h3 className={styles.applyTitle}>
            {status === 'running' && '⏳ Applying...'}
            {status === 'success' && '✓ Apply Complete'}
            {status === 'failed' && '✕ Apply Failed'}
            {status === 'pending' && '⏳ Starting apply...'}
          </h3>
          {status === 'running' && <span className={styles.applyTimer}>{Math.floor(elapsed / 60)}m {elapsed % 60}s</span>}
        </div>

        {status === 'running' && (
          <div className={styles.applyRunning}>
            <div className={styles.applySpinner} />
            <span>Terraform is creating/updating resources...</span>
          </div>
        )}

        {stale && status === 'running' && (
          <div className={styles.applyError}>
            <strong>Warning:</strong> Apply appears to be stalled — no output for over 2 minutes. The terraform process may be waiting for input or experiencing issues. You can discard this run from the workspace page.
          </div>
        )}

        {error && (
          <div className={styles.applyError}>
            {error.toLowerCase().includes('stale') ? (
              <>
                <strong>Plan is stale.</strong> The infrastructure state changed since this plan was created (another apply or manual change happened). You need to trigger a new run to get a fresh plan.
              </>
            ) : (
              <><strong>Error:</strong> {error.substring(0, 500)}</>
            )}
          </div>
        )}

        {/* Summary bar */}
        {parsed.summary && (
          <div className={styles.applySummaryBar}>
            <span className={styles.applySumCreated}>+{created} created</span>
            <span className={styles.applySumUpdated}>~{updated} changed</span>
            <span className={styles.applySumDestroyed}>-{destroyed} destroyed</span>
          </div>
        )}

        {/* View toggle */}
        {output && (
          <div className={styles.applyViewToggle}>
            <button className={`${styles.togBtn} ${viewMode === 'structured' ? styles.togActive : ''}`} onClick={() => setViewMode('structured')}>Structured</button>
            <button className={`${styles.togBtn} ${viewMode === 'raw' ? styles.togActive : ''}`} onClick={() => setViewMode('raw')}>Raw Log</button>
          </div>
        )}

        {/* Structured view */}
        {viewMode === 'structured' && output && (
          <div className={styles.applyResources}>
            {parsed.resources.filter(r => r.action !== 'creating').map((r, i) => (
              <div key={i} className={styles.applyResRow}>
                <span className={`${styles.applyResAction} ${styles[`applyRes_${r.action}`]}`}>
                  {r.action === 'created' ? '+' : r.action === 'updated' ? '~' : r.action === 'destroyed' ? '-' : '?'} {r.action.toUpperCase()}
                </span>
                <span className={styles.applyResAddr}>{r.address}</span>
                {r.duration && <span className={styles.applyResDur}>{r.duration}</span>}
                {r.id && <span className={styles.applyResId}>{r.id.length > 40 ? r.id.slice(0, 40) + '...' : r.id}</span>}
              </div>
            ))}

            {/* Outputs */}
            {Object.keys(parsed.outputs).length > 0 && (
              <div className={styles.applyOutputs}>
                <h4 className={styles.applyOutputsTitle}>Outputs</h4>
                {Object.entries(parsed.outputs).map(([k, v]) => (
                  <div key={k} className={styles.applyOutputRow}>
                    <span className={styles.applyOutputKey}>{k}</span>
                    <span className={styles.applyOutputVal}>{v}</span>
                  </div>
                ))}
              </div>
            )}

            {/* Errors */}
            {parsed.errors.length > 0 && (
              <div className={styles.applyErrors}>
                {parsed.errors.map((e, i) => (
                  <div key={i} className={styles.applyErrorItem}>{e}</div>
                ))}
              </div>
            )}
          </div>
        )}

        {/* Raw view */}
        {viewMode === 'raw' && output && (
          <pre className={styles.applyOutput}>{output}</pre>
        )}

        {status === 'success' && (
          <div className={styles.applySuccess}>
            ✓ Infrastructure has been updated. Check the State tab for current resources.
          </div>
        )}
      </div>
    </div>
  );
};

const RunDetailPage: React.FC = () => {
  const { id: workspaceId, runId, orgSlug } = useParams<{ id: string; runId: string; orgSlug: string }>();
  const { permissions, isLoading: permsLoading } = useWorkspacePermissions(workspaceId);
  const { isAdmin, isOperator } = useOrgRole();
  // While permissions are loading, admins get access; once loaded, use actual permissions
  const canApply = permissions ? !!permissions.canApply : isAdmin;
  const basePath = `/app/${orgSlug || 'local'}`;
  const [run, setRun] = useState<Run | null>(null);
  const [loading, setLoading] = useState(true);
  const [done, setDone] = useState(false);
  const [elapsed, setElapsed] = useState(0);
  const [viewMode, setViewMode] = useState<'structured' | 'raw'>('structured');
  const [applyRequested, setApplyRequested] = useState(false);
  const [applyLoading, setApplyLoading] = useState(false);
  const [applyError, setApplyError] = useState<string | null>(null);
  const [policyEval, setPolicyEval] = useState<PolicyEvaluationDto | null>(null);
  const [planStages, setPlanStages] = useState<{ id: string; label: string; status: 'pending' | 'running' | 'done' | 'error' }[]>([
    { id: 'init', label: 'Init', status: 'pending' },
    { id: 'validate', label: 'Validate', status: 'pending' },
    { id: 'plan', label: 'Plan', status: 'pending' },
    { id: 'analyze', label: 'Analyze', status: 'pending' },
  ]);

  const { data: report } = useRunReport(done ? (runId ?? null) : null);

  // Fetch policy evaluation results when run is done
  useEffect(() => {
    if (!done || !runId) return;
    getPolicyResults(runId).then(data => {
      // API returns { message: "..." } when no evaluation exists
      if (data && 'summary' in data) setPolicyEval(data);
    }).catch(() => { /* no policy results */ });
  }, [done, runId]);

  const pollRun = useCallback(async () => {
    if (!runId) return;
    try {
      const data = await getRun(runId);
      setRun(data);
      setLoading(false);
      const idx = getStageIndex(data.currentStage);
      const failed = data.status === 'Failed' || data.status === 'TimedOut';
      // Map backend stages to our 4 plan sub-stages
      const stageMap: Record<number, number> = { 0: -1, 1: -1, 2: 0, 3: 1, 4: 2, 5: 3, 6: 3, 7: 3, 8: 3 };
      const planIdx = stageMap[idx] ?? -1;
      setPlanStages(prev => prev.map((s, i) => {
        if (isTerminal(data.status)) {
          if (i <= planIdx) return { ...s, status: failed && i === planIdx ? 'error' : 'done' };
          return { ...s, status: 'pending' };
        }
        if (i < planIdx) return { ...s, status: 'done' };
        if (i === planIdx) return { ...s, status: 'running' };
        return { ...s, status: 'pending' };
      }));
      if (isTerminal(data.status)) setDone(true);
    } catch { /* keep polling */ }
  }, [runId]);

  useEffect(() => { pollRun(); const i = setInterval(() => { if (!done) pollRun(); }, 2000); return () => clearInterval(i); }, [pollRun, done]);
  useEffect(() => { if (done) return; const t = setInterval(() => setElapsed(e => e + 1), 1000); return () => clearInterval(t); }, [done]);

  // SSE real-time updates while run is not terminal
  useSSE(!done ? (runId ?? null) : null, () => { pollRun(); });

  const formatTime = (s: number) => { const m = Math.floor(s / 60); return m > 0 ? `${m}m ${s % 60}s` : `${s}s`; };

  if (loading) return <div className={styles.page}><SkeletonScreen variant="run-detail" /></div>;
  if (!run) return <div className={styles.page}><p className={styles.emptyText}>Run not found.</p><button className={styles.discardBtn} onClick={pollRun}>Retry</button></div>;

  const planSummary = report?.planSummary;
  const riskChanges = report?.riskClassifications ?? [];
  const violations = report?.policyViolations ?? [];
  const costEstimation = report?.costEstimation;
  const logs = report?.executionLogs ?? [];
  const parsedErrors = run.error?.message ? parseTerraformErrors(run.error.message) : [];
  const planSuccess = done && (run.status === 'Success' || run.status === 'PolicyOverrideRequired' || run.status === 'PolicyFailed');
  const planFailed = done && (run.status === 'Failed' || run.status === 'TimedOut');
  const policyFailed = run.status === 'PolicyFailed';
  const policyNeedsOverride = run.status === 'PolicyOverrideRequired';
  const policyPassed = done && !planFailed && !policyFailed && !policyNeedsOverride;
  const alreadyApplied = !!run.applyStatus; // has apply data (success, failed, or running)
  const canConfirmApply = policyPassed && canApply && !alreadyApplied;
  const showApplyResults = alreadyApplied || applyRequested;
  const activeStep = getActiveStep(run, applyRequested || alreadyApplied);

  return (
    <div className={styles.page}>
      {/* Breadcrumb */}
      <div className={styles.breadcrumb}>
        <Link to={`${basePath}/workspaces`} className={styles.crumbLink}>Workspaces</Link>
        <span className={styles.crumbSep}>/</span>
        <Link to={`${basePath}/workspaces/${workspaceId}`} className={styles.crumbLink}>{workspaceId?.slice(0, 8)}</Link>
        <span className={styles.crumbSep}>/</span>
        <span className={styles.crumbCurrent}>Run {runId?.slice(0, 8)}</span>
      </div>

      {/* Header */}
      <div className={styles.header}>
        <div>
          <h1 className={styles.title}>{run.sourceRef?.repository?.split('\\').pop() ?? `Run ${runId?.slice(0, 8)}`}</h1>
          <div className={styles.meta} aria-live="polite">
            <StatusBadge status={mapRunStatus(run.status)} />
            <span className={styles.metaItem}>⏱ {run.durationMs ? `${(run.durationMs / 1000).toFixed(1)}s` : formatTime(elapsed)}</span>
            <span className={styles.metaItem}>{run.environment?.toUpperCase()}</span>
            <span className={styles.metaItem}>by {run.initiatedBy}</span>
          </div>
        </div>
      </div>

      {/* Horizontal step indicator */}
      <div className={styles.steps}>
        {STEPS.map((step, i) => {
          let status: 'done' | 'active' | 'upcoming' | 'error' | 'warning' = 'upcoming';
          if (planFailed && i === 0) status = 'error';
          else if (done && !planFailed && i === 0) status = 'done'; // plan done
          else if (done && !planFailed && i === 1) status = 'done'; // cost done
          else if (done && !planFailed && i === 2) {
            // Policy check step
            if (policyFailed) status = 'error';
            else if (policyNeedsOverride) status = 'warning';
            else status = 'done';
          }
          else if (done && !planFailed && !policyFailed && i === 3) {
            // Confirm step
            if (policyNeedsOverride) status = 'warning';
            else if (applyRequested || alreadyApplied) status = 'done';
            else if (policyPassed) status = 'active';
          }
          else if ((applyRequested || alreadyApplied) && i === 4) {
            if (run.applyStatus === 'success') status = 'done';
            else if (run.applyStatus === 'failed') status = 'error';
            else status = 'active';
          }
          else if (!done && i === 0) status = 'active';

          return (
            <React.Fragment key={step.id}>
              {i > 0 && <div className={`${styles.stepLine} ${(status === 'done' || status === 'warning') ? styles.stepLineDone : ''}`} />}
              <div className={`${styles.step} ${styles[`step_${status}`]}`}>
                <div className={styles.stepDot}>
                  {status === 'done' && <span>✓</span>}
                  {status === 'active' && <span className={styles.stepPulse} />}
                  {status === 'error' && <span>✕</span>}
                  {status === 'warning' && <span>⚠</span>}
                </div>
                <span className={styles.stepLabel}>{step.label}</span>
              </div>
            </React.Fragment>
          );
        })}
      </div>

      {/* Plan sub-stages (while running) */}
      {!done && (
        <div className={styles.planProgress}>
          <h3 className={styles.planProgressTitle}>Planning</h3>
          <div className={styles.planStages}>
            {planStages.map(s => (
              <div key={s.id} className={`${styles.planStage} ${styles[`ps_${s.status}`]}`}>
                {s.status === 'done' && <span className={styles.psCheck}>✓</span>}
                {s.status === 'running' && <span className={styles.psSpinner} />}
                {s.status === 'error' && <span className={styles.psError}>✕</span>}
                {s.status === 'pending' && <span className={styles.psPending}>○</span>}
                <span>{s.label}</span>
              </div>
            ))}
          </div>
          <div className={styles.runningBar}>
            <div className={styles.runningDot} />
            <span>Executing terraform commands...</span>
          </div>
        </div>
      )}

      {/* Plan Results — only shown when plan is done */}
      {done && (
        <div className={styles.planResults}>
          <div className={styles.planHeader}>
            <h2 className={styles.planTitle}>
              {planFailed ? '✕ Plan Failed' : '✓ Plan Finished'}
            </h2>
            <div className={styles.planTimestamps}>
              <span>Started {new Date(run.createdAt).toLocaleString()}</span>
              {run.completedAt && <span>Finished {new Date(run.completedAt).toLocaleString()}</span>}
            </div>
          </div>

          {/* Resource summary */}
          {planSummary && (
            <div className={styles.resourceSummary}>
              <ResourceSummaryBar creates={planSummary.creates} updates={planSummary.updates} destroys={planSummary.destroys} />
              <div className={styles.resourceMeta}>
                Resources: {planSummary.creates + planSummary.updates + planSummary.destroys} to change
              </div>
            </div>
          )}

          {/* Cost Estimation panel (Requirement 17.1-17.6, 17.8) */}
          {!planFailed && runId && <CostEstimationPanel runId={runId} />}

          {/* Structured / Raw toggle */}
          <div className={styles.viewToggle}>
            <button className={`${styles.togBtn} ${viewMode === 'structured' ? styles.togActive : ''}`} onClick={() => setViewMode('structured')}>Structured</button>
            <button className={`${styles.togBtn} ${viewMode === 'raw' ? styles.togActive : ''}`} onClick={() => setViewMode('raw')}>Raw Log</button>
            {logs.length > 0 && (
              <button className={styles.dlBtn} onClick={() => {
                const text = logs.map(l => `[${l.timestamp}] [${l.stage}] ${l.message}`).join('\n');
                const blob = new Blob([text], { type: 'text/plain' });
                const a = document.createElement('a'); a.href = URL.createObjectURL(blob); a.download = `run-${runId?.slice(0,8)}.log`; a.click();
              }}>↓ Download log</button>
            )}
          </div>

          {viewMode === 'structured' ? (
            riskChanges.length > 0 ? <PlanDiffView changes={riskChanges} /> : <p className={styles.emptyText}>No resource changes detected.</p>
          ) : (
            <pre className={styles.rawLog}>{logs.map(l => `[${new Date(l.timestamp).toLocaleTimeString()}] [${l.stage}] ${l.message}`).join('\n') || 'No logs available.'}</pre>
          )}

          {/* Diagnostics */}
          {parsedErrors.length > 0 && (
            <div className={styles.diagSection}>
              <h3 className={styles.diagTitle}>Diagnostics <span className={styles.diagCount}>{parsedErrors.length}</span></h3>
              {parsedErrors.map((err, i) => (
                <div key={i} className={`${styles.diag} ${err.severity === 'warning' ? styles.diagWarn : styles.diagErr}`}>
                  <div className={styles.diagHead}>
                    <span className={`${styles.diagBadge} ${err.severity === 'warning' ? styles.diagBadgeWarn : styles.diagBadgeErr}`}>
                      {err.severity === 'error' ? '✕' : '⚠'} {err.severity}
                    </span>
                    <span className={styles.diagName}>{err.title}</span>
                  </div>
                  {err.file && (
                    <div className={styles.diagLoc}>
                      <code className={styles.diagFile}>📄 {err.file}{err.line ? `:${err.line}` : ''}</code>
                      {err.context && <code className={styles.diagCtx}>{err.context}</code>}
                    </div>
                  )}
                  {err.line && (
                    <div className={styles.diagCode}>
                      <div className={styles.diagCodeLine}><span className={styles.ln}>{err.line}</span><span>{err.context || '...'}</span></div>
                    </div>
                  )}
                  {err.detail && <div className={styles.diagDesc}>{err.detail}</div>}
                </div>
              ))}
            </div>
          )}

          {/* TFLint / Checkov results */}
          {done && <StaticAnalysisPanel data={report?.staticAnalysis} />}

          {/* Policy Check Results */}
          {done && !planFailed && (
            <PolicyCheckPanel
              evaluation={policyEval}
              runStatus={run.status}
              onOverrideSuccess={() => {
                // Re-fetch run and policy results after override
                pollRun();
                if (runId) getPolicyResults(runId).then(data => {
                  if (data && 'summary' in data) setPolicyEval(data);
                }).catch(() => {});
              }}
            />
          )}

          {/* Discard bar for policy-blocked runs */}
          {done && (policyFailed || policyNeedsOverride) && !applyRequested && (
            <div className={styles.confirmBar}>
              <span className={styles.confirmText}>
                {policyFailed ? 'Policy check failed — hard-mandatory violations detected.' : 'Policy check requires override — soft-mandatory violations detected.'}
              </span>
              <div className={styles.confirmBtns}>
                <button className={styles.discardBtn} onClick={async () => {
                  if (!confirm('Discard this run? The workspace will be unlocked.')) return;
                  try { await discardRun(runId!); pollRun(); } catch { }
                }}>Discard Run</button>
              </div>
            </div>
          )}

          {/* Confirm & Apply — only for unapplied runs */}
          {canConfirmApply && !applyRequested && (
            <div className={styles.confirmBar}>
              <span className={styles.confirmText}>
                {planSummary ? `${planSummary.creates} to add, ${planSummary.updates} to change, ${planSummary.destroys} to destroy` : 'Review complete'}
              </span>
              <div className={styles.confirmBtns}>
                <button className={styles.discardBtn}>Discard</button>
                <button className={styles.applyBtn} disabled={applyLoading} onClick={async () => {
                  setApplyLoading(true); setApplyError(null);
                  try {
                    await applyRun(runId!);
                    setApplyRequested(true);
                  } catch (err: any) {
                    setApplyError(err?.message ?? 'Failed to start apply');
                  }
                  setApplyLoading(false);
                }}>
                  {applyLoading ? 'Starting...' : 'Confirm & Apply →'}
                </button>
              </div>
              {applyError && <div style={{ color: 'var(--color-error)', fontSize: 'var(--font-size-xs)', marginTop: 'var(--space-2)' }}>⚠ {applyError}</div>}
            </div>
          )}

          {/* Apply phase — polls for real apply status or shows completed results */}
          {(applyRequested || alreadyApplied) && (
            <ApplyPhase runId={runId!} />
          )}

          {/* Promotion pipeline — promote after successful apply, review pending promotions,
              and view the dev -> staging -> production chain (Requirements 8.1, 8.2, 8.8) */}
          {workspaceId && runId && (
            <PromotionPanel
              workspaceId={workspaceId}
              runId={runId}
              canPromote={run.applyStatus === 'success' && canApply}
              canReview={isOperator}
              sourceEnvironment={run.environment}
            />
          )}
        </div>
      )}
    </div>
  );
};

export default RunDetailPage;
