import React, { useState, useEffect, useCallback } from 'react';
import { useNavigate } from 'react-router-dom';
import { getRun, type Run } from '../../api/client';
import StatusBadge from '../common/StatusBadge';
import type { RunDisplayStatus } from '../../types';
import styles from './RunProgress.module.css';

interface RunProgressProps {
  runId: string;
  workspaceId: string;
  workspaceName: string;
  onClose: () => void;
}

interface Stage {
  id: string;
  label: string;
  icon: string;
  status: 'pending' | 'running' | 'done' | 'error' | 'skipped';
  duration?: number;
}

const INITIAL_STAGES: Stage[] = [
  { id: 'queued', label: 'Queued', icon: '⏳', status: 'pending' },
  { id: 'static_analysis', label: 'Static Analysis', icon: '🔍', status: 'pending' },
  { id: 'init', label: 'Terraform Init', icon: '⚙️', status: 'pending' },
  { id: 'validate', label: 'Terraform Validate', icon: '✅', status: 'pending' },
  { id: 'plan', label: 'Terraform Plan', icon: '📋', status: 'pending' },
  { id: 'analysis', label: 'Plan Analysis', icon: '📊', status: 'pending' },
  { id: 'policy', label: 'Policy Check', icon: '🛡️', status: 'pending' },
  { id: 'reporting', label: 'Report Generation', icon: '📄', status: 'pending' },
];

function mapRunStatus(status: string): RunDisplayStatus {
  const map: Record<string, RunDisplayStatus> = {
    Running: 'Applying', Success: 'Applied', Failed: 'Errored',
    Cancelled: 'Cancelled', Queued: 'Planning', TimedOut: 'Errored',
  };
  return map[status] ?? 'Planning';
}

function getStageIndex(stage: string): number {
  const map: Record<string, number> = {
    Queued: 0, StaticAnalysis: 1, Init: 2, Validate: 3,
    Plan: 4, Analysis: 5, Policy: 6, Cost: 6, Reporting: 7, Complete: 8,
  };
  return map[stage] ?? 0;
}

function isTerminal(status: string): boolean {
  return ['Success', 'Failed', 'TimedOut', 'Cancelled'].includes(status);
}

/** Parse and display Terraform errors in a professional format like Terraform Cloud */
interface ParsedError {
  severity: 'error' | 'warning';
  title: string;
  file?: string;
  line?: number;
  context?: string;
  detail: string;
}

function parseTerraformErrors(raw: string): ParsedError[] {
  const errors: ParsedError[] = [];
  // Match patterns like: Error: <title>\n\n  on <file> line <num>...\n\n<detail>
  // Also: Error: <title> on <file> line <num>, in <context>: <num>: <code> ( <detail>
  const blocks = raw.split(/(?=(?:Error|Warning):)/g).filter(b => b.trim());

  for (const block of blocks) {
    const severity = block.startsWith('Warning:') ? 'warning' : 'error';
    
    // Try to extract structured info
    const titleMatch = block.match(/^(?:Error|Warning):\s*(.+?)(?:\n|$)/);
    const fileLineMatch = block.match(/on\s+([\w./\\-]+(?:\.tf|\.tfvars|\.json))\s+line\s+(\d+)/i);
    const contextMatch = block.match(/in\s+((?:resource|data|module|variable|output|locals|provider)\s+"[^"]*"(?:\s+"[^"]*")?)/i);
    const codeLineMatch = block.match(/(\d+):\s+(.+?)(?:\s*\(|\s*$)/m);

    const title = titleMatch ? titleMatch[1].trim() : block.split('\n')[0].replace(/^(?:Error|Warning):\s*/, '').trim();
    
    // Extract the detail/description (everything after the location info)
    let detail = '';
    const detailPatterns = [
      /The root module input variable[^.]+\./,
      /There is no closing brace[^.]+\./,
      /This may be caused by[^.]+\./,
      /The Terraform configuration must be valid[^.]+\./,
      /Use a -var or -var-file[^.]+\./,
    ];
    for (const p of detailPatterns) {
      const m = block.match(p);
      if (m) { detail += (detail ? ' ' : '') + m[0]; }
    }
    if (!detail) {
      // Fallback: use everything after the first line
      const lines = block.split('\n').slice(1).map(l => l.trim()).filter(Boolean);
      detail = lines.join(' ').replace(/\s+/g, ' ').trim();
    }

    errors.push({
      severity,
      title: title.replace(/\s+/g, ' ').substring(0, 200),
      file: fileLineMatch?.[1],
      line: fileLineMatch ? parseInt(fileLineMatch[2]) : undefined,
      context: contextMatch?.[1],
      detail: detail.substring(0, 500),
    });
  }

  // If no structured errors found, return the raw message as one error
  if (errors.length === 0) {
    errors.push({ severity: 'error', title: 'Execution Error', detail: raw.substring(0, 500) });
  }

  return errors;
}

const TerraformErrorDisplay: React.FC<{ error: string }> = ({ error }) => {
  const parsed = parseTerraformErrors(error);

  return (
    <div className={styles.errorContainer}>
      {parsed.map((err, i) => (
        <div key={i} className={`${styles.errorBlock} ${err.severity === 'warning' ? styles.errorBlockWarning : ''}`}>
          <div className={styles.errorHeader}>
            <span className={styles.errorSeverity}>
              {err.severity === 'error' ? '✕' : '⚠'} {err.severity === 'error' ? 'Error' : 'Warning'}
            </span>
            <span className={styles.errorTitle}>{err.title}</span>
          </div>
          {(err.file || err.context) && (
            <div className={styles.errorLocation}>
              {err.file && (
                <span className={styles.errorFile}>
                  <span className={styles.errorFileIcon}>📄</span>
                  {err.file}
                  {err.line !== undefined && <span className={styles.errorLine}>:{err.line}</span>}
                </span>
              )}
              {err.context && (
                <span className={styles.errorContext}>{err.context}</span>
              )}
            </div>
          )}
          {err.line !== undefined && err.file && (
            <div className={styles.errorCodeBlock}>
              {err.line > 1 && <div className={styles.errorCodeLine}><span className={styles.lineNum}>{err.line - 1}</span><span className={styles.lineCode}>  ...</span></div>}
              <div className={`${styles.errorCodeLine} ${styles.errorCodeLineHighlight}`}>
                <span className={styles.lineNum}>{err.line}</span>
                <span className={styles.lineCode}>{err.context ? `  ${err.context.split('"')[0]}"${err.context.split('"')[1]}" ...` : '  <source line>'}</span>
              </div>
              <div className={styles.errorCodeLine}><span className={styles.lineNum}>{err.line + 1}</span><span className={styles.lineCode}>  ...</span></div>
            </div>
          )}
          {err.detail && (
            <div className={styles.errorDetail}>{err.detail}</div>
          )}
        </div>
      ))}
    </div>
  );
};

const RunProgress: React.FC<RunProgressProps> = ({ runId, workspaceId, workspaceName, onClose }) => {
  const navigate = useNavigate();
  const [stages, setStages] = useState<Stage[]>(INITIAL_STAGES);
  const [run, setRun] = useState<Run | null>(null);
  const [elapsed, setElapsed] = useState(0);
  const [done, setDone] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // Poll for run status
  const pollRun = useCallback(async () => {
    try {
      const data = await getRun(runId);
      setRun(data);

      const currentIdx = getStageIndex(data.currentStage);
      const isFailed = data.status === 'Failed' || data.status === 'TimedOut';

      setStages(prev => prev.map((s, i) => {
        if (i < currentIdx) return { ...s, status: 'done' };
        if (i === currentIdx) return { ...s, status: isFailed ? 'error' : 'running' };
        return { ...s, status: 'pending' };
      }));

      if (isTerminal(data.status)) {
        setDone(true);
        // Mark all stages up to current as done
        setStages(prev => prev.map((s, i) => {
          if (i < currentIdx) return { ...s, status: 'done' };
          if (i === currentIdx) return { ...s, status: isFailed ? 'error' : 'done' };
          if (i > currentIdx) return { ...s, status: isFailed ? 'skipped' : 'done' };
          return s;
        }));
      }

      if (data.error) {
        setError(data.error.message);
      }
    } catch (err: any) {
      // Keep polling even on transient errors
    }
  }, [runId]);

  useEffect(() => {
    pollRun();
    const interval = setInterval(() => {
      if (!done) pollRun();
    }, 2000);
    return () => clearInterval(interval);
  }, [pollRun, done]);

  // Elapsed timer
  useEffect(() => {
    if (done) return;
    const timer = setInterval(() => setElapsed(e => e + 1), 1000);
    return () => clearInterval(timer);
  }, [done]);

  const formatTime = (secs: number) => {
    const m = Math.floor(secs / 60);
    const s = secs % 60;
    return m > 0 ? `${m}m ${s}s` : `${s}s`;
  };

  const handleViewDetails = () => {
    navigate(`/workspaces/${workspaceId}/runs/${runId}`);
    onClose();
  };

  return (
    <div className={styles.overlay}>
      <div className={styles.container}>
        {/* Header */}
        <div className={styles.header}>
          <div className={styles.headerLeft}>
            <h2 className={styles.title}>
              {done ? (run?.status === 'Success' ? '✅ Run Complete' : '❌ Run Failed') : '🚀 Running Plan...'}
            </h2>
            <span className={styles.subtitle}>
              {workspaceName} · {runId.slice(0, 8)}
            </span>
          </div>
          <div className={styles.headerRight}>
            {run && <StatusBadge status={mapRunStatus(run.status)} />}
            <span className={styles.timer}>⏱ {formatTime(elapsed)}</span>
          </div>
        </div>

        {/* Progress bar */}
        <div className={styles.progressBarTrack}>
          <div
            className={`${styles.progressBarFill} ${done && run?.status !== 'Success' ? styles.progressError : ''}`}
            style={{
              width: `${Math.min(100, ((stages.filter(s => s.status === 'done').length) / stages.length) * 100 + (done ? 0 : 5))}%`
            }}
          />
        </div>

        {/* Stages */}
        <div className={styles.stages}>
          {stages.map((stage, i) => (
            <div key={stage.id} className={`${styles.stage} ${styles[`stage_${stage.status}`]}`}>
              <div className={styles.stageIndicator}>
                {stage.status === 'done' && <span className={styles.checkmark}>✓</span>}
                {stage.status === 'running' && <span className={styles.spinner} />}
                {stage.status === 'error' && <span className={styles.errorMark}>✕</span>}
                {stage.status === 'pending' && <span className={styles.pendingDot} />}
                {stage.status === 'skipped' && <span className={styles.skippedDash}>—</span>}
              </div>
              <div className={styles.stageContent}>
                <span className={styles.stageIcon}>{stage.icon}</span>
                <span className={styles.stageLabel}>{stage.label}</span>
              </div>
              {i < stages.length - 1 && (
                <div className={`${styles.connector} ${stage.status === 'done' ? styles.connectorDone : ''}`} />
              )}
            </div>
          ))}
        </div>

        {/* Error message — parsed Terraform-style */}
        {error && <TerraformErrorDisplay error={error} />}

        {/* Live log preview */}
        {run?.status === 'Running' && (
          <div className={styles.logPreview}>
            <div className={styles.logDot} />
            <span>Executing terraform commands...</span>
          </div>
        )}

        {/* Actions */}
        <div className={styles.actions}>
          {done ? (
            <>
              <button className={styles.btnSecondary} onClick={onClose}>Close</button>
              <button className={styles.btnPrimary} onClick={handleViewDetails}>View Run Details →</button>
            </>
          ) : (
            <button className={styles.btnSecondary} onClick={onClose}>Run in Background</button>
          )}
        </div>
      </div>
    </div>
  );
};

export default RunProgress;
