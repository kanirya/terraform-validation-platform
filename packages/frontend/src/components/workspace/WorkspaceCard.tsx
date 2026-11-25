import React from 'react';
import type { Workspace } from '../../types';
import StatusBadge from '../common/StatusBadge';
import EnvironmentTierBadge from './EnvironmentTierBadge';
import styles from './WorkspaceCard.module.css';

interface WorkspaceCardProps {
  workspace: Workspace;
  onClick: (id: string) => void;
}

const WorkspaceCard: React.FC<WorkspaceCardProps> = ({ workspace, onClick }) => {
  const updated = new Date(workspace.lastUpdated).toLocaleDateString();

  return (
    <div
      className={styles.card}
      onClick={() => onClick(workspace.id)}
      onKeyDown={(e) => { if (e.key === 'Enter') onClick(workspace.id); }}
      role="button"
      tabIndex={0}
      aria-label={`Workspace ${workspace.name}`}
    >
      <div className={styles.header}>
        <h3 className={styles.name}>{workspace.name}</h3>
        <div style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-2)' }}>
          <EnvironmentTierBadge tier={workspace.environmentTier} />
          {workspace.lastRunStatus && <StatusBadge status={workspace.lastRunStatus} size="sm" />}
        </div>
      </div>
      <div className={styles.meta}>
        <span className={styles.metaItem}>📦 {workspace.resourceCount} resources</span>
        <span className={styles.metaItem}>TF {workspace.terraformVersion}</span>
        <span className={styles.metaItem}>{workspace.executionMode}</span>
        {workspace.terraformDirectoryPath && (
          <span className={styles.metaItem}>📂 {workspace.terraformDirectoryPath}</span>
        )}
      </div>
      {workspace.tags.length > 0 && (
        <div className={styles.tags}>
          {workspace.tags.map((tag) => (
            <span key={tag} className={styles.tag}>{tag}</span>
          ))}
        </div>
      )}
      <div className={styles.updated}>Updated {updated}</div>
    </div>
  );
};

export default WorkspaceCard;
