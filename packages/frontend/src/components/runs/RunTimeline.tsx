import React from 'react';
import type { RunStage } from '../../types';
import styles from './RunTimeline.module.css';

const ALL_STAGES: RunStage[] = [
  'Triggered', 'Planning', 'Plan Finished', 'Policy Check',
  'Cost Estimation', 'Needs Confirmation', 'Applying', 'Applied',
];

interface RunTimelineProps {
  currentStage: RunStage;
  errorStage?: RunStage;
  onStageClick?: (stage: RunStage) => void;
}

function getStageState(
  stage: RunStage,
  currentStage: RunStage,
  errorStage?: RunStage,
): 'completed' | 'active' | 'pending' | 'error' {
  if (errorStage === stage) return 'error';
  const currentIdx = ALL_STAGES.indexOf(currentStage);
  const stageIdx = ALL_STAGES.indexOf(stage);
  if (stageIdx < currentIdx) return 'completed';
  if (stageIdx === currentIdx) return 'active';
  return 'pending';
}

const STAGE_ICONS: Record<string, string> = {
  completed: '✓',
  active: '●',
  pending: '○',
  error: '✕',
};

const RunTimeline: React.FC<RunTimelineProps> = ({ currentStage, errorStage, onStageClick }) => (
  <div className={styles.timeline} role="list" aria-label="Run stages">
    {ALL_STAGES.map((stage, i) => {
      const state = getStageState(stage, currentStage, errorStage);
      const isLast = i === ALL_STAGES.length - 1;
      const prevState = i > 0 ? getStageState(ALL_STAGES[i - 1], currentStage, errorStage) : null;

      return (
        <div key={stage} className={styles.stage} role="listitem">
          {i > 0 && (
            <div
              className={`${styles.line} ${
                prevState === 'completed' || prevState === 'active'
                  ? styles.lineCompleted
                  : styles.linePending
              }`}
            />
          )}
          <button
            className={styles.stageBtn}
            onClick={() => onStageClick?.(stage)}
            aria-label={`${stage}: ${state}`}
          >
            <div className={`${styles.circle} ${styles[state]}`}>
              {STAGE_ICONS[state]}
            </div>
            <span className={styles.stageLabel}>{stage}</span>
          </button>
        </div>
      );
    })}
  </div>
);

export default RunTimeline;
