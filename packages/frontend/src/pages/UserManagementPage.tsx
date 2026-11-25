import React, { useState, useEffect } from 'react';
import { listOrgMembers, addOrgMember, updateMemberRole, deactivateMember, activateMember, addTeamMember, removeTeamMember, getUserEffectiveAccess, type OrgMember, type EffectiveAccessSummary } from '../api/client';
import Button from '../components/common/Button';
import Modal from '../components/common/Modal';
import TeamPicker from '../components/common/TeamPicker';
import styles from './UserManagementPage.module.css';

const ROLES = ['admin', 'manager', 'operator', 'viewer'];

const UserManagementPage: React.FC = () => {
  const [members, setMembers] = useState<OrgMember[]>([]);
  const [loading, setLoading] = useState(true);
  const [showAdd, setShowAdd] = useState(false);
  const [addEmail, setAddEmail] = useState('');
  const [addPassword, setAddPassword] = useState('');
  const [addName, setAddName] = useState('');
  const [addRole, setAddRole] = useState('viewer');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [teamPickerUserId, setTeamPickerUserId] = useState<string | null>(null);
  const [expandedUserId, setExpandedUserId] = useState<string | null>(null);
  const [effectiveAccess, setEffectiveAccess] = useState<Record<string, EffectiveAccessSummary>>({});
  const [accessLoading, setAccessLoading] = useState<Record<string, boolean>>({});

  const getOrgId = () => {
    const session = sessionStorage.getItem('selected_org');
    if (session) return session;
    try { const orgs = JSON.parse(localStorage.getItem('auth_orgs') ?? '[]'); if (orgs[0]?.id) return orgs[0].id; } catch { }
    const selected = sessionStorage.getItem('selected_org_id');
    if (selected) return selected;
    return null;
  };

  const fetchMembers = async () => {
    setLoading(true);
    try { const orgId = getOrgId(); if (orgId) setMembers(await listOrgMembers(orgId)); } catch { }
    setLoading(false);
  };

  useEffect(() => { fetchMembers(); }, []);

  const handleAdd = async () => {
    setSaving(true); setError(null);
    try {
      const orgId = getOrgId();
      if (!orgId) { setError('No organization found'); setSaving(false); return; }
      await addOrgMember(orgId, { email: addEmail, password: addPassword || undefined, fullName: addName || undefined, role: addRole });
      setShowAdd(false); setAddEmail(''); setAddPassword(''); setAddName(''); setAddRole('viewer');
      await fetchMembers();
    } catch (err: any) { setError(err?.message ?? 'Failed'); }
    setSaving(false);
  };

  const handleRoleChange = async (userId: string, role: string) => {
    const orgId = getOrgId();
    if (!orgId) return;
    try { await updateMemberRole(orgId, userId, role); await fetchMembers(); } catch { }
  };

  const handleDeactivate = async (userId: string) => {
    if (!confirm('Deactivate this user? They will lose all access.')) return;
    const orgId = getOrgId();
    if (!orgId) return;
    try { await deactivateMember(orgId, userId); await fetchMembers(); } catch { }
  };

  const handleActivate = async (userId: string) => {
    if (!confirm('Activate this user? They will regain access based on their role and team memberships.')) return;
    const orgId = getOrgId();
    if (!orgId) return;
    try { await activateMember(orgId, userId); await fetchMembers(); } catch { }
  };

  const handleAddToTeam = async (userId: string, teamId: string) => {
    setTeamPickerUserId(null);
    try { await addTeamMember(teamId, userId); await fetchMembers(); } catch { }
  };

  const handleRemoveFromTeam = async (userId: string, teamId: string) => {
    if (!confirm('Remove this user from the team?')) return;
    try { await removeTeamMember(teamId, userId); await fetchMembers(); } catch { }
  };

  const handleToggleAccess = async (userId: string) => {
    if (expandedUserId === userId) { setExpandedUserId(null); return; }
    setExpandedUserId(userId);
    if (effectiveAccess[userId]) return;
    const orgId = getOrgId();
    if (!orgId) return;
    setAccessLoading(prev => ({ ...prev, [userId]: true }));
    try {
      const data = await getUserEffectiveAccess(orgId, userId);
      setEffectiveAccess(prev => ({ ...prev, [userId]: data }));
    } catch { }
    setAccessLoading(prev => ({ ...prev, [userId]: false }));
  };

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <h1 className={styles.title}>Users</h1>
        <Button variant="primary" size="sm" onClick={() => setShowAdd(true)}>+ Add User</Button>
      </div>

      {loading ? <div className={styles.loading}>Loading...</div> : (
        <div className={styles.table}>
          <div className={styles.tableHeader}>
            <span>User</span><span>Role</span><span>Teams</span><span>Status</span><span>Actions</span>
          </div>
          {members.map(m => {
            const access = effectiveAccess[m.userId];
            const isExpanded = expandedUserId === m.userId;
            return (
              <React.Fragment key={m.userId}>
                <div className={styles.tableRow}>
                  <div className={styles.userInfo}>
                    <span className={styles.userName}>{m.fullName}</span>
                    <span className={styles.userEmail}>{m.email}</span>
                  </div>
                  <select className={styles.roleSelect} value={m.role} onChange={e => handleRoleChange(m.userId, e.target.value)}>
                    {ROLES.map(r => <option key={r} value={r}>{r}</option>)}
                  </select>
                  <div className={styles.teamList} style={{ display: 'flex', flexWrap: 'wrap', gap: 4, alignItems: 'center' }}>
                    {m.teams?.map(t => (
                      <span key={t.id} style={{ display: 'inline-flex', alignItems: 'center', gap: 2, background: 'var(--frosted)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-full)', padding: '1px 8px', fontSize: 'var(--font-size-xs)' }}>
                        {t.name}
                        <button style={{ background: 'none', border: 'none', cursor: 'pointer', color: 'var(--color-error)', fontSize: 10, padding: 0, lineHeight: 1 }} onClick={() => handleRemoveFromTeam(m.userId, t.id)} title="Remove from team">×</button>
                      </span>
                    )) || '—'}
                    <div style={{ position: 'relative', display: 'inline-block' }}>
                      <button style={{ background: 'none', border: '1px solid var(--accent)', borderRadius: 'var(--radius-full)', color: 'var(--accent)', fontSize: 10, padding: '1px 6px', cursor: 'pointer', fontFamily: 'var(--font-family)' }} onClick={() => setTeamPickerUserId(teamPickerUserId === m.userId ? null : m.userId)}>+ Team</button>
                      {teamPickerUserId === m.userId && (
                        <TeamPicker
                          excludeTeamIds={m.teams?.map(t => t.id) ?? []}
                          orgId={getOrgId() ?? ''}
                          onSelect={(teamId) => handleAddToTeam(m.userId, teamId)}
                          onClose={() => setTeamPickerUserId(null)}
                        />
                      )}
                    </div>
                  </div>
                  <span className={`${styles.status} ${m.isActive ? styles.statusActive : styles.statusInactive}`}>
                    {m.isActive ? 'Active' : 'Inactive'}
                  </span>
                  <div style={{ display: 'flex', gap: 4 }}>
                    <button className={styles.actionBtn} onClick={() => handleToggleAccess(m.userId)} title="View effective access" style={{ fontSize: 12 }}>{isExpanded ? '▲' : '▼'}</button>
                    {m.isActive ? (
                      <button className={styles.actionBtn} onClick={() => handleDeactivate(m.userId)} title="Deactivate">🚫</button>
                    ) : (
                      <button className={styles.actionBtn} onClick={() => handleActivate(m.userId)} title="Activate" style={{ color: 'var(--color-success)' }}>✓</button>
                    )}
                  </div>
                </div>
                {isExpanded && (
                  <div style={{ padding: 'var(--space-3) var(--space-4)', borderBottom: '1px solid var(--border-color)', background: 'var(--frosted)' }}>
                    {accessLoading[m.userId] ? (
                      <div style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-xs)' }}>Loading access summary...</div>
                    ) : access ? (
                      access.isOrgAdmin ? (
                        <span style={{ background: 'var(--accent-muted)', color: 'var(--accent)', padding: '2px 10px', borderRadius: 'var(--radius-full)', fontSize: 'var(--font-size-xs)', fontWeight: 600 }}>Full Access (Org Admin)</span>
                      ) : access.workspaces.length === 0 ? (
                        <div style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-xs)' }}>No workspace access</div>
                      ) : (
                        <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                          {access.workspaces.map(w => (
                            <div key={w.workspaceId} style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-3)', fontSize: 'var(--font-size-xs)' }}>
                              <span style={{ fontFamily: 'var(--font-mono)', fontWeight: 600, minWidth: 120 }}>{w.workspaceName}</span>
                              <span style={{ color: 'var(--text-muted)', minWidth: 50 }}>{w.accessLevel}</span>
                              <div style={{ display: 'flex', gap: 4, flexWrap: 'wrap' }}>
                                {w.canPlan && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Plan</span>}
                                {w.canApply && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Apply</span>}
                                {w.canDestroy && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Destroy</span>}
                                {w.canManageVariables && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Vars</span>}
                                {w.canManageSettings && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Settings</span>}
                                {w.canDelete && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Delete</span>}
                              </div>
                              {w.contributingTeams.length > 0 && <span style={{ color: 'var(--text-muted)', fontSize: 9 }}>via {w.contributingTeams.join(', ')}</span>}
                            </div>
                          ))}
                        </div>
                      )
                    ) : (
                      <div style={{ color: 'var(--color-error)', fontSize: 'var(--font-size-xs)' }}>Unable to load access summary</div>
                    )}
                  </div>
                )}
              </React.Fragment>
            );
          })}
        </div>
      )}

      <Modal open={showAdd} onClose={() => setShowAdd(false)} title="Add User">
        <div className={styles.form}>
          <div className={styles.field}><label>Email</label><input value={addEmail} onChange={e => setAddEmail(e.target.value)} placeholder="user@company.com" /></div>
          <div className={styles.field}><label>Full Name</label><input value={addName} onChange={e => setAddName(e.target.value)} placeholder="Jane Doe" /></div>
          <div className={styles.field}><label>Password</label><input type="password" value={addPassword} onChange={e => setAddPassword(e.target.value)} placeholder="Min 8 chars" /></div>
          <div className={styles.field}><label>Role</label><select value={addRole} onChange={e => setAddRole(e.target.value)}>{ROLES.map(r => <option key={r} value={r}>{r}</option>)}</select></div>
          {error && <div className={styles.error}>{error}</div>}
          <div className={styles.formActions}>
            <Button variant="secondary" size="sm" onClick={() => setShowAdd(false)}>Cancel</Button>
            <Button variant="primary" size="sm" onClick={handleAdd} loading={saving}>Add User</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
};

export default UserManagementPage;
