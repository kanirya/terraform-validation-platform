import React, { useState, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../contexts/AuthContext';
import { getMyAccess, type MyAccessSummary } from '../api/client';
import { fetchApi } from '../api/http';
import Button from '../components/common/Button';
import AiKeyManager from '../components/common/AiKeyManager';
import styles from './ProfilePage.module.css';

const ProfilePage: React.FC = () => {
  const { user, logout, isAuthenticated, refreshUser } = useAuth();
  const navigate = useNavigate();
  const [editing, setEditing] = useState(false);
  const [fullName, setFullName] = useState(user?.fullName ?? '');
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [saving, setSaving] = useState(false);
  const [nameSuccess, setNameSuccess] = useState(false);
  const [nameError, setNameError] = useState<string | null>(null);
  const [pwdSuccess, setPwdSuccess] = useState(false);
  const [pwdError, setPwdError] = useState<string | null>(null);
  const [myAccess, setMyAccess] = useState<MyAccessSummary | null>(null);
  const [accessLoading, setAccessLoading] = useState(true);

  useEffect(() => {
    if (!isAuthenticated) { setAccessLoading(false); return; }
    (async () => {
      try { setMyAccess(await getMyAccess()); } catch { }
      setAccessLoading(false);
    })();
  }, [isAuthenticated]);

  const handleUpdateName = async () => {
    setSaving(true); setNameError(null); setNameSuccess(false);
    try {
      await fetchApi<any>('/api/v1/auth/profile', {
        method: 'PUT',
        body: JSON.stringify({ fullName }),
      });
      setNameSuccess(true);
      setEditing(false);
      refreshUser();
      setTimeout(() => setNameSuccess(false), 3000);
    } catch (err: any) { setNameError(err?.message ?? 'Failed'); }
    setSaving(false);
  };

  const handleChangePassword = async () => {
    if (newPassword !== confirmPassword) { setPwdError('Passwords do not match'); return; }
    if (newPassword.length < 8) { setPwdError('Password must be at least 8 characters'); return; }
    setSaving(true); setPwdError(null); setPwdSuccess(false);
    try {
      await fetchApi<any>('/api/v1/auth/change-password', {
        method: 'POST',
        body: JSON.stringify({ currentPassword, newPassword }),
      });
      setPwdSuccess(true); setCurrentPassword(''); setNewPassword(''); setConfirmPassword('');
      setTimeout(() => setPwdSuccess(false), 3000);
    } catch (err: any) { setPwdError(err?.message ?? 'Failed'); }
    setSaving(false);
  };

  const handleLogout = () => { logout(); navigate('/login'); };

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <h1 className={styles.title}>My Profile</h1>
      </div>

      <div className={styles.grid}>
        {/* Left column */}
        <div>
          <div className={styles.section}>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: 'var(--space-4)' }}>
              <h2 className={styles.sectionTitle} style={{ margin: 0 }}>Profile Information</h2>
              {!editing && <button onClick={() => setEditing(true)} style={{ background: 'none', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-md)', padding: '4px 12px', fontSize: '12px', color: 'var(--text-secondary)', cursor: 'pointer', fontFamily: 'var(--font-family)' }}>Edit Profile</button>}
            </div>
            <div className={styles.profileCard}>
              <div className={styles.avatarLarge}>
                {user?.fullName ? user.fullName.split(' ').map(n => n[0]).join('').toUpperCase().slice(0, 2) : 'U'}
              </div>
              <div className={styles.profileInfo}>
                {editing ? (
                  <>
                    <div className={styles.field}>
                      <label>Full Name</label>
                      <input className={styles.input} value={fullName} onChange={e => setFullName(e.target.value)} autoFocus />
                    </div>
                    <div className={styles.field}>
                      <label>Email</label>
                      <input className={styles.input} value={user?.email ?? ''} disabled />
                      <span className={styles.hint}>Email cannot be changed</span>
                    </div>
                    {nameError && <div className={styles.error}>⚠ {nameError}</div>}
                    <div style={{ display: 'flex', gap: 8 }}>
                      <Button variant="primary" size="sm" onClick={handleUpdateName} loading={saving}>Save</Button>
                      <button onClick={() => { setEditing(false); setFullName(user?.fullName ?? ''); setNameError(null); }} style={{ background: 'none', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-md)', padding: '4px 12px', fontSize: '12px', color: 'var(--text-secondary)', cursor: 'pointer', fontFamily: 'var(--font-family)' }}>Cancel</button>
                    </div>
                  </>
                ) : (
                  <>
                    <div>
                      <div style={{ fontSize: '18px', fontWeight: 600, color: 'var(--text-primary)' }}>{user?.fullName ?? 'Unknown'}</div>
                      <div style={{ fontSize: '13px', color: 'var(--text-muted)', marginTop: 2 }}>{user?.email}</div>
                    </div>
                    {nameSuccess && <div className={styles.success}>✓ Name updated</div>}
                  </>
                )}
              </div>
            </div>
          </div>

          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>My Teams</h2>
            {accessLoading ? (
              <div style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-sm)' }}>Loading...</div>
            ) : myAccess?.isOrgAdmin ? (
              <span style={{ background: 'var(--accent-muted)', color: 'var(--accent)', padding: '2px 12px', borderRadius: 'var(--radius-full)', fontSize: 'var(--font-size-xs)', fontWeight: 600 }}>Organization Admin — Full Access</span>
            ) : !myAccess || myAccess.teams.length === 0 ? (
              <div style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-sm)' }}>Not assigned to any teams</div>
            ) : (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-2)' }}>
                {myAccess.teams.map(t => (
                  <div key={t.teamId} style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-3)', padding: 'var(--space-2) var(--space-3)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-sm)', fontSize: 'var(--font-size-sm)' }}>
                    <span style={{ fontWeight: 600, color: 'var(--text-primary)' }}>{t.teamName}</span>
                    <span style={{ background: 'var(--accent-muted)', color: 'var(--accent)', padding: '1px 8px', borderRadius: 'var(--radius-full)', fontSize: 10 }}>{t.role}</span>
                  </div>
                ))}
              </div>
            )}
          </div>

          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>My Workspace Access</h2>
            {accessLoading ? (
              <div style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-sm)' }}>Loading...</div>
            ) : myAccess?.isOrgAdmin ? (
              <span style={{ background: 'var(--accent-muted)', color: 'var(--accent)', padding: '2px 12px', borderRadius: 'var(--radius-full)', fontSize: 'var(--font-size-xs)', fontWeight: 600 }}>Organization Admin — Full Access</span>
            ) : !myAccess || myAccess.workspaces.length === 0 ? (
              <div style={{ color: 'var(--text-muted)', fontSize: 'var(--font-size-sm)' }}>No workspace access</div>
            ) : (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 'var(--space-1)' }}>
                {myAccess.workspaces.map(w => (
                  <div key={w.workspaceId} style={{ display: 'flex', alignItems: 'center', gap: 'var(--space-3)', padding: 'var(--space-2) var(--space-3)', border: '1px solid var(--border-color)', borderRadius: 'var(--radius-sm)', fontSize: 'var(--font-size-xs)', flexWrap: 'wrap' }}>
                    <span style={{ fontFamily: 'var(--font-mono)', fontWeight: 600, minWidth: 120, color: 'var(--text-primary)' }}>{w.workspaceName}</span>
                    <span style={{ color: 'var(--text-muted)', minWidth: 50 }}>{w.accessLevel}</span>
                    <div style={{ display: 'flex', gap: 4, flexWrap: 'wrap' }}>
                      {w.canPlan && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Plan</span>}
                      {w.canApply && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Apply</span>}
                      {w.canDestroy && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Destroy</span>}
                      {w.canManageVariables && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Vars</span>}
                      {w.canManageSettings && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Settings</span>}
                      {w.canDelete && <span style={{ fontSize: 9, padding: '1px 4px', borderRadius: 'var(--radius-sm)', background: 'var(--frosted)', color: 'var(--text-secondary)' }}>Delete</span>}
                    </div>
                  </div>
                ))}
              </div>
            )}
          </div>
        </div>

        {/* Right column */}
        <div>
          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>Change Password</h2>
            <div className={styles.form}>
              <div className={styles.field}>
                <label>Current Password</label>
                <input className={styles.input} type="password" value={currentPassword} onChange={e => setCurrentPassword(e.target.value)} />
              </div>
              <div className={styles.field}>
                <label>New Password</label>
                <input className={styles.input} type="password" value={newPassword} onChange={e => setNewPassword(e.target.value)} placeholder="Min 8 chars" />
              </div>
              <div className={styles.field}>
                <label>Confirm Password</label>
                <input className={styles.input} type="password" value={confirmPassword} onChange={e => setConfirmPassword(e.target.value)} />
              </div>
              {pwdError && <div className={styles.error}>⚠ {pwdError}</div>}
              {pwdSuccess && <div className={styles.success}>✓ Password changed</div>}
              <Button variant="primary" size="sm" onClick={handleChangePassword} loading={saving} disabled={!currentPassword || !newPassword}>Change Password</Button>
            </div>
          </div>

          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>Personal AI Keys</h2>
            <p style={{ fontSize: 'var(--font-size-sm)', color: 'var(--text-secondary)', margin: '0 0 var(--space-4)' }}>
              Add your own API keys for any AI model provider. AI chat uses your personal key instead of the company key. The infrastructure agent uses it only when neither the company nor the server has a key. Keys are validated on save.
            </p>
            <AiKeyManager scope="personal" />
          </div>

          <div className={styles.section}>
            <h2 className={styles.sectionTitle}>Session</h2>
            <p className={styles.sessionInfo}>Signed in as {user?.email}</p>
            <Button variant="danger" size="sm" onClick={handleLogout}>Sign Out</Button>
          </div>
        </div>
      </div>
    </div>
  );
};

export default ProfilePage;
