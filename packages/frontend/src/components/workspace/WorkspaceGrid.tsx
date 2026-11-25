import React from 'react';
import type { Workspace } from '../../types';
import WorkspaceCard from './WorkspaceCard';
import styles from './WorkspaceGrid.module.css';

interface WorkspaceGridProps {
  workspaces: Workspace[];
  onSelect: (id: string) => void;
}

const WorkspaceGrid: React.FC<WorkspaceGridProps> = ({ workspaces, onSelect }) => (
  <div className={styles.grid}>
    {workspaces.map((ws) => (
      <WorkspaceCard key={ws.id} workspace={ws} onClick={onSelect} />
    ))}
  </div>
);

export default WorkspaceGrid;
