import React, { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useRunTriggers } from '../../hooks/useRunTriggers';
import { listWorkspaces, type WorkspaceDetail } from '../../api/client';
import { useOrgRole } from '../../hooks/useOrgRole';
import Button from '../common/Button';
import EmptyState from '../common/EmptyState';
import styles from './RunTriggersPanel.module.css';

interface Props { workspaceId: string; }

const RunTriggersPanel: React.FC<Props> = ({ workspaceId }) => {
  const { data: triggers, isLoading, create, remove, creating } = useRunTriggers(workspaceId);
  const { data: workspaces } = useQuery<WorkspaceDetail[]>({ queryKey: ['workspaces'], queryFn: () => listWorkspaces() });
  const { isOperator } = useOrgRole();
  const [selectedWs, setSelectedWs] = useState('');

  const outgoing = triggers?.filter(t => t.sourceWorkspaceId === workspaceId) ?? [];
  const incoming = triggers?.filter(t => t.destinationWorkspaceId === workspaceId) ?? [];

  const getWsName = (id: string) => workspaces?.find(w => w.id === id)?.name ?? id.slice(0, 8);

  const handleAdd = async () => {
    if (!selectedWs) return;
    await create({ sourceWorkspaceId: workspaceId, destinationWorkspaceId: selectedWs });
    setSelectedWs('');
  };

  const handleRemove = async (id: string) => {
    if (!confirm('Remove this trigger?')) return;
    await remove(id);
  };

  if (isLoading) return <div className={styles.section}>Loading triggers...</div>;

  if (!triggers?.length && !isOperator) {
    return <EmptyState illustration="trigger" title="No Run Triggers" description="No triggers configured for this workspace." />;
  }

  if (!triggers?.length) {
    return (
      <div className={styles.section}>
        <EmptyState illustration="trigger" title="No Run Triggers" description="Triggers automatically start runs in other workspaces when this workspace applies successfully." actionLabel="Configure Trigger" onAction={() => {}} />
        <div className={styles.addRow}>
          <select className={styles.select} value={selectedWs} onChange={e => setSelectedWs(e.target.value)}>
            <option value="">Select destination workspace...</option>
            {workspaces?.filter(w => w.id !== workspaceId).map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
          </select>
          <Button variant="primary" size="sm" onClick={handleAdd} loading={creating}>Add</Button>
        </div>
      </div>
    );
  }

  return (
    <div className={styles.section}>
      <h3 className={styles.title}>Run Triggers</h3>
      <p className={styles.desc}>Triggers automatically start runs in downstream workspaces after a successful apply.</p>

      {outgoing.length > 0 && (
        <div className={styles.group}>
          <div className={styles.groupTitle}>This workspace triggers:</div>
          {outgoing.map(t => (
            <div key={t.id} className={styles.triggerItem}>
              <div><span className={styles.triggerName}>→ {getWsName(t.destinationWorkspaceId)}</span><div className={styles.triggerMeta}>Added {new Date(t.createdAt).toLocaleDateString()}</div></div>
              {isOperator && <button className={styles.removeBtn} onClick={() => handleRemove(t.id)}>Remove</button>}
            </div>
          ))}
        </div>
      )}

      {incoming.length > 0 && (
        <div className={styles.group}>
          <div className={styles.groupTitle}>Triggered by:</div>
          {incoming.map(t => (
            <div key={t.id} className={styles.triggerItem}>
              <div><span className={styles.triggerName}>← {getWsName(t.sourceWorkspaceId)}</span><div className={styles.triggerMeta}>Added {new Date(t.createdAt).toLocaleDateString()}</div></div>
              {isOperator && <button className={styles.removeBtn} onClick={() => handleRemove(t.id)}>Remove</button>}
            </div>
          ))}
        </div>
      )}

      {isOperator && (
        <div className={styles.addRow}>
          <select className={styles.select} value={selectedWs} onChange={e => setSelectedWs(e.target.value)}>
            <option value="">Add destination workspace...</option>
            {workspaces?.filter(w => w.id !== workspaceId && !outgoing.some(t => t.destinationWorkspaceId === w.id)).map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
          </select>
          <Button variant="primary" size="sm" onClick={handleAdd} loading={creating}>Add Trigger</Button>
        </div>
      )}
    </div>
  );
};

export default RunTriggersPanel;
