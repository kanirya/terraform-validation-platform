import React, { useState, useEffect } from 'react';
import { listTeams, createTeam, deleteTeam, getTeam, assignTeamWorkspace, revokeWorkspaceAccess, getAvailableWorkspacesForTeam, addTeamMember, removeTeamMember, updateTeamMemberRole, updateWorkspaceAccess, type TeamDto, type TeamDetail } from '../api/client';
import { useAuth } from '../contexts/AuthContext';
import { useOrgRole } from '../hooks/useOrgRole';
import Button from '../components/common/Button';
import Modal from '../components/common/Modal';
import MemberPicker from '../components/common/MemberPicker';
import styles from './TeamManagementPage.module.css';

const ACCESS_LEVELS = ['read', 'plan', 'write', 'admin'];
const PERM_FLAGS = [
  { key: 'canPlan', label: 'Plan' },
  { key: 'canApply', label: 'Apply' },
  { key: 'canDestroy', label: 'Destroy' },
  { key: 'canManageVariables', label: 'Vars' },
  { key: 'canManageSettings', label: 'Settings' },
  { key: 'canDelete', label: 'Delete' },
] as const;

const TeamManagementPage: React.FC = () => {
  const [teams, setTeams] = useState<TeamDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [showCreate, setShowCreate] = useState(false);
  const [newName, setNewName] = useState('');
  const [newDesc, setNewDesc] = useState('');
  const [saving, setSaving] = useState(false);
  const [selectedTeam, setSelectedTeam] = useState<TeamDetail | null>(null);
  const [availableWs, setAvailableWs] = useState<{ id: string; name: string; terraformDirectoryPath: string; environmentName: string }[]>([]);
  const [showWsPicker, setShowWsPicker] = useState(false);
  const [showMemberPicker, setShowMemberPicker] = useState(false);
  const [toast, setToast] = useState<string | null>(null);

  const { user } = useAuth();
  const { isAdmin } = useOrgRole();

  // Check if current user is manager of selected team
  const isTeamManager = selectedTeam?.members.some(m => m.userId === user?.id && m.role === 'manager') ?? false;
  const canManage = isAdmin || isTeamManager;

  const showToast = (msg: string) => { setToast(msg); setTimeout(() => setToast(null), 3000); };

  const getOrgId = () => {
    const session = sessionStorage.getItem('selected_org');
    if (session) return session;
    try { return JSON.parse(localStorage.getItem('auth_orgs') ?? '[]')[0]?.id; } catch { return null; }
  };

  const fetchTeams = async () => {
    setLoading(true);
    try { const orgId = getOrgId(); if (orgId) setTeams(await listTeams(orgId)); } catch { }
    setLoading(false);
  };

  useEffect(() => { fetchTeams(); }, []);

  const handleCreate = async () => {
    const orgId = getOrgId();
    if (!orgId || !newName.trim()) return;
    setSaving(true);
    try { await createTeam({ organizationId: orgId, name: newName, description: newDesc || undefined }); setShowCreate(false); setNewName(''); setNewDesc(''); await fetchTeams(); } catch { }
    setSaving(false);
  };

  const handleDelete = async (teamId: string) => {
    if (!confirm('Delete this team?')) return;
    try { await deleteTeam(teamId); await fetchTeams(); setSelectedTeam(null); } catch { }
  };

  const handleSelectTeam = async (teamId: string) => {
    try {
      const detail = await getTeam(teamId);
      setSelectedTeam(detail);
      try { setAvailableWs(await getAvailableWorkspacesForTeam(teamId)); } catch { setAvailableWs([]); }
    } catch { }
    setShowWsPicker(false);
    setShowMemberPicker(false);
  };

  const handleAssignWorkspace = async (wsId: string) => {
    if (!selectedTeam) return;
    setShowWsPicker(false);
    try {
      await assignTeamWorkspace(selectedTeam.id, { workspaceId: wsId, accessLevel: 'read', canPlan: true });
      await handleSelectTeam(selectedTeam.id);
    } catch { showToast('Failed to assign workspace'); }
  };

  const handleRevokeWorkspace = async (wsId: string) => {
    if (!selectedTeam || !confirm('Remove this workspace assignment?')) return;
    try { await revokeWorkspaceAccess(selectedTeam.id, wsId); await handleSelectTeam(selectedTeam.id); } catch { showToast('Failed to revoke workspace'); }
  };

  const handleAddMember = async (userId: string) => {
    if (!selectedTeam) return;
    setShowMemberPicker(false);
    try { await addTeamMember(selectedTeam.id, userId); await handleSelectTeam(selectedTeam.id); } catch { showToast('Failed to add member'); }
  };

  const handleRemoveMember = async (userId: string) => {
    if (!selectedTeam || !confirm('Remove this member from the team?')) return;
    try { await removeTeamMember(selectedTeam.id, userId); await handleSelectTeam(selectedTeam.id); } catch { showToast('Failed to remove member'); }
  };

  const handleRoleChange = async (userId: string, newRole: string) => {
    if (!selectedTeam) return;
    const prev = selectedTeam.members.find(m => m.userId === userId)?.role;
    // Optimistic update
    setSelectedTeam(t => t ? { ...t, members: t.members.map(m => m.userId === userId ? { ...m, role: newRole } : m) } : t);
    try {
      await updateTeamMemberRole(selectedTeam.id, userId, newRole);
    } catch {
      // Rollback
      setSelectedTeam(t => t ? { ...t, members: t.members.map(m => m.userId === userId ? { ...m, role: prev ?? m.role } : m) } : t);
      showToast('Failed to update role');
    }
  };

  const handleAccessLevelChange = async (wsId: string, accessLevel: string) => {
    if (!selectedTeam) return;
    const prevWs = selectedTeam.workspaces.find(w => w.workspaceId === wsId);
    setSelectedTeam(t => t ? { ...t, workspaces: t.workspaces.map(w => w.workspaceId === wsId ? { ...w, accessLevel } : w) } : t);
    try {
      await updateWorkspaceAccess(selectedTeam.id, wsId, { accessLevel });
    } catch {
      setSelectedTeam(t => t ? { ...t, workspaces: t.workspaces.map(w => w.workspaceId === wsId ? { ...w, accessLevel: prevWs?.accessLevel ?? w.accessLevel } : w) } : t);
      showToast('Failed to update access level');
    }
  };

  const handlePermFlagChange = async (wsId: string, flag: string, value: boolean) => {
    if (!selectedTeam) return;
    const prevWs = selectedTeam.workspaces.find(w => w.workspaceId === wsId);
    setSelectedTeam(t => t ? { ...t, workspaces: t.workspaces.map(w => w.workspaceId === wsId ? { ...w, [flag]: value } : w) } : t);
    try {
      await updateWorkspaceAccess(selectedTeam.id, wsId, { [flag]: value });
    } catch {
      if (prevWs) {
        setSelectedTeam(t => t ? { ...t, workspaces: t.workspaces.map(w => w.workspaceId === wsId ? { ...w, [flag]: (prevWs as any)[flag] } : w) } : t);
      }
      showToast('Failed to update permission');
    }
  };

  return (
    <div className={styles.page}>
      {toast && <div style={{ position: 'fixed', top: 16, right: 16, background: 'var(--color-error)', color: '#fff', padding: 'var(--space-2) var(--space-4)', borderRadius: 'var(--radius-md)', fontSize: 'var(--font-size-sm)', zIndex: 200 }}>{toast}</div>}
      <div className={styles.header}>
        <h1 className={styles.title}>Teams</h1>
        <Button variant="primary" size="sm" onClick={() => setShowCreate(true)}>+ Create Team</Button>
      </div>

      <div className={styles.layout}>
        <div className={styles.teamList}>
          {loading ? <div className={styles.loading}>Loading...</div> : teams.length === 0 ? (
            <div className={styles.empty}>No teams yet. Create one to organize workspace access.</div>
          ) : teams.map(t => (
            <button key={t.id} className={`${styles.teamCard} ${selectedTeam?.id === t.id ? styles.teamCardActive : ''}`} onClick={() => handleSelectTeam(t.id)}>
              <div className={styles.teamName}>{t.name}</div>
              <div className={styles.teamMeta}>{t.memberCount} members · {t.workspaceCount} workspaces</div>
            </button>
          ))}
        </div>

        <div className={styles.teamDetail}>
          {selectedTeam ? (
            <>
              <div className={styles.detailHeader}>
                <h2>{selectedTeam.name}</h2>
                {canManage && <button className={styles.deleteBtn} onClick={() => handleDelete(selectedTeam.id)}>Delete Team</button>}
              </div>
              {selectedTeam.description && <p className={styles.detailDesc}>{selectedTeam.description}</p>}

              <h3 className={styles.sectionTitle}>Members ({selectedTeam.members.length})</h3>
              <div className={styles.memberList}>
                {selectedTeam.members.map(m => (
                  <div key={m.userId} className={styles.memberRow}>
                    <span className={styles.memberName}>{m.fullName}</span>
                    <span className={styles.memberEmail}>{m.email}</span>
                    {canManage ? (
                      <select className={styles.memberRole} style={{ background: 'var(--accent-muted)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-full)', padding: '1px var(--space-2)', fontSize: '10px', color: 'var(--accent)', cursor: 'pointer', fontFamily: 'var(--font-family)' }} value={m.role} onChange={e => handleRoleChange(m.userId, e.target.value)}>
                        <option value="member">member</option>
                        <option value="manager">manager</option>
                      </select>
                    ) : (
                      <span className={styles.memberRole}>{m.role}</span>
                    )}
                    {canManage && (
                      <button className={styles.deleteBtn} style={{ fontSize: 10, padding: '1px var(--space-2)' }} onClick={() => handleRemoveMember(m.userId)} title="Remove member">✕</button>
                    )}
                  </div>
                ))}
                {selectedTeam.members.length === 0 && <div className={styles.empty}>No members assigned</div>}
              </div>
              {canManage && (
                <div style={{ marginTop: 'var(--space-2)', position: 'relative', display: 'inline-block' }}>
                  <button className={styles.deleteBtn} style={{ borderColor: 'var(--accent)', color: 'var(--accent)' }} onClick={() => setShowMemberPicker(!showMemberPicker)}>+ Add Member</button>
                  {showMemberPicker && <MemberPicker teamId={selectedTeam.id} onSelect={handleAddMember} onClose={() => setShowMemberPicker(false)} />}
                </div>
              )}

              <h3 className={styles.sectionTitle}>Workspace Access ({selectedTeam.workspaces.length})</h3>
              {canManage && (
                <div style={{ marginBottom: 'var(--space-2)', position: 'relative', display: 'inline-block' }}>
                  <button className={styles.deleteBtn} style={{ borderColor: 'var(--accent)', color: 'var(--accent)' }} onClick={() => setShowWsPicker(!showWsPicker)}>+ Assign Workspace</button>
                  {showWsPicker && (
                    <div style={{ position: 'absolute', top: '100%', left: 0, marginTop: 4, minWidth: 260, background: 'var(--surface-bg)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-lg)', boxShadow: 'var(--shadow-md)', zIndex: 100, overflow: 'hidden' }}>
                      {availableWs.length === 0 ? (
                        <div style={{ padding: 'var(--space-3)', textAlign: 'center', fontSize: 'var(--font-size-xs)', color: 'var(--text-muted)' }}>No available workspaces</div>
                      ) : availableWs.map(w => (
                        <div key={w.id} style={{ padding: 'var(--space-2) var(--space-3)', cursor: 'pointer', borderBottom: '1px solid var(--border-color)', transition: 'background 0.15s' }} onClick={() => handleAssignWorkspace(w.id)} onMouseEnter={e => (e.currentTarget.style.background = 'var(--frosted)')} onMouseLeave={e => (e.currentTarget.style.background = 'transparent')}>
                          <div style={{ fontSize: 'var(--font-size-sm)', fontWeight: 600, color: 'var(--text-primary)' }}>{w.name}</div>
                          <div style={{ fontSize: 10, color: 'var(--text-muted)' }}>{w.environmentName} · {w.terraformDirectoryPath}</div>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              )}
              <div className={styles.accessList}>
                {selectedTeam.workspaces.map(w => (
                  <div key={w.workspaceId} className={styles.accessRow}>
                    <span className={styles.wsName}>{w.workspaceName}</span>
                    {canManage ? (
                      <select className={styles.wsLevel} style={{ background: 'var(--frosted)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-sm)', padding: '1px var(--space-1)', fontSize: 'var(--font-size-xs)', color: 'var(--text-primary)', cursor: 'pointer', fontFamily: 'var(--font-family)' }} value={w.accessLevel} onChange={e => handleAccessLevelChange(w.workspaceId, e.target.value)}>
                        {ACCESS_LEVELS.map(l => <option key={l} value={l}>{l}</option>)}
                      </select>
                    ) : (
                      <span className={styles.wsLevel}>{w.accessLevel}</span>
                    )}
                    {canManage ? (
                      <div className={styles.permBadges}>
                        {PERM_FLAGS.map(f => (
                          <label key={f.key} style={{ display: 'flex', alignItems: 'center', gap: 2, fontSize: 9, color: 'var(--text-secondary)', cursor: 'pointer', userSelect: 'none' }}>
                            <input type="checkbox" checked={(w as any)[f.key]} onChange={e => handlePermFlagChange(w.workspaceId, f.key, e.target.checked)} style={{ accentColor: 'var(--accent)' }} />
                            {f.label}
                          </label>
                        ))}
                      </div>
                    ) : (
                      <div className={styles.permBadges}>
                        {w.canPlan && <span className={styles.permBadge}>Plan</span>}
                        {w.canApply && <span className={styles.permBadge}>Apply</span>}
                        {w.canDestroy && <span className={styles.permBadge}>Destroy</span>}
                        {w.canManageVariables && <span className={styles.permBadge}>Vars</span>}
                        {w.canManageSettings && <span className={styles.permBadge}>Settings</span>}
                        {w.canDelete && <span className={styles.permBadge}>Delete</span>}
                      </div>
                    )}
                    {canManage && <button className={styles.deleteBtn} style={{ fontSize: 10, padding: '1px var(--space-2)' }} onClick={() => handleRevokeWorkspace(w.workspaceId)}>✕</button>}
                  </div>
                ))}
                {selectedTeam.workspaces.length === 0 && <div className={styles.empty}>No workspaces assigned</div>}
              </div>
            </>
          ) : (
            <div className={styles.noSelection}>Select a team to view details</div>
          )}
        </div>
      </div>

      <Modal open={showCreate} onClose={() => setShowCreate(false)} title="Create Team">
        <div className={styles.form}>
          <div className={styles.field}><label>Team Name</label><input value={newName} onChange={e => setNewName(e.target.value)} placeholder="Engineering" autoFocus /></div>
          <div className={styles.field}><label>Description</label><input value={newDesc} onChange={e => setNewDesc(e.target.value)} placeholder="Optional" /></div>
          <div className={styles.formActions}>
            <Button variant="secondary" size="sm" onClick={() => setShowCreate(false)}>Cancel</Button>
            <Button variant="primary" size="sm" onClick={handleCreate} loading={saving} disabled={!newName.trim()}>Create</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
};

export default TeamManagementPage;
