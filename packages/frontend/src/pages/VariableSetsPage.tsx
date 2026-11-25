import React, { useState } from 'react';
import { useVariableSets } from '../hooks/useVariableSets';
import { useOrgRole } from '../hooks/useOrgRole';
import Button from '../components/common/Button';
import Modal from '../components/common/Modal';
import SkeletonScreen from '../components/common/SkeletonScreen';
import EmptyState from '../components/common/EmptyState';
import styles from './VariableSetsPage.module.css';

const VariableSetsPage: React.FC = () => {
  const { data: sets, isLoading, isError, refetch } = useVariableSets();
  const { create, remove, creating } = useVariableSets();
  const { isOperator } = useOrgRole();
  const [showCreate, setShowCreate] = useState(false);
  const [name, setName] = useState('');
  const [desc, setDesc] = useState('');
  const [scope, setScope] = useState('global');

  const handleCreate = async () => {
    if (!name.trim()) return;
    await create({ name: name.trim(), description: desc.trim() || undefined, scope });
    setShowCreate(false); setName(''); setDesc(''); setScope('global');
  };

  const handleDelete = async (id: string, setName: string) => {
    if (!confirm(`Delete variable set "${setName}"? All variables will be removed.`)) return;
    await remove(id);
  };

  if (isLoading) return <div className={styles.page}><SkeletonScreen variant="table" rows={5} columns={4} /></div>;
  if (isError) return <div className={styles.page}><p>Failed to load. <button onClick={() => refetch()}>Retry</button></p></div>;

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <h1 className={styles.title}>Variable Sets</h1>
        {isOperator && <Button variant="primary" size="sm" onClick={() => setShowCreate(true)}>Create Variable Set</Button>}
      </div>

      {!sets || sets.length === 0 ? (
        <EmptyState
          illustration="variable"
          title="No Variable Sets"
          description="Variable sets let you reuse variables across multiple workspaces."
          actionLabel={isOperator ? 'Create Variable Set' : undefined}
          onAction={isOperator ? () => setShowCreate(true) : undefined}
        />
      ) : (
        <table className={styles.table}>
          <thead><tr><th>Name</th><th>Scope</th><th>Variables</th><th>Workspaces</th><th></th></tr></thead>
          <tbody>
            {sets.map(s => (
              <tr key={s.id}>
                <td><span className={styles.nameLink}>{s.name}{s.description && <><br/><small style={{color:'var(--text-secondary)',fontWeight:400}}>{s.description}</small></>}</span></td>
                <td><span className={styles.scopeBadge}>{s.scope}</span></td>
                <td>{s.variables.length}</td>
                <td>{s.scope === 'global' ? 'All' : s.workspaceAssignments.length}</td>
                <td className={styles.actions}>
                  {isOperator && <button className={styles.deleteBtn} onClick={() => handleDelete(s.id, s.name)}>Delete</button>}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      <Modal open={showCreate} onClose={() => setShowCreate(false)} title="Create Variable Set">
        <div style={{display:'flex',flexDirection:'column',gap:12,padding:'8px 0'}}>
          <div><label style={{fontSize:12,color:'var(--text-secondary)'}}>Name</label><input style={{width:'100%',padding:'8px',background:'rgba(255,255,255,0.05)',border:'1px solid rgba(255,255,255,0.1)',borderRadius:4,color:'var(--text-primary)',marginTop:4}} value={name} onChange={e=>setName(e.target.value)} placeholder="e.g. Production Defaults" /></div>
          <div><label style={{fontSize:12,color:'var(--text-secondary)'}}>Description</label><input style={{width:'100%',padding:'8px',background:'rgba(255,255,255,0.05)',border:'1px solid rgba(255,255,255,0.1)',borderRadius:4,color:'var(--text-primary)',marginTop:4}} value={desc} onChange={e=>setDesc(e.target.value)} placeholder="Optional description" /></div>
          <div><label style={{fontSize:12,color:'var(--text-secondary)'}}>Scope</label><select style={{width:'100%',padding:'8px',background:'rgba(255,255,255,0.05)',border:'1px solid rgba(255,255,255,0.1)',borderRadius:4,color:'var(--text-primary)',marginTop:4}} value={scope} onChange={e=>setScope(e.target.value)}><option value="global">Global (all workspaces)</option><option value="workspace-specific">Workspace-specific</option></select></div>
          <div style={{display:'flex',justifyContent:'flex-end',gap:8,marginTop:8}}>
            <Button variant="secondary" size="sm" onClick={()=>setShowCreate(false)}>Cancel</Button>
            <Button variant="primary" size="sm" onClick={handleCreate} loading={creating}>Create</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
};

export default VariableSetsPage;
