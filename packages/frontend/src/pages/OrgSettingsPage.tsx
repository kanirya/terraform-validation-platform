import React, { useState, useEffect } from 'react';
import { Link } from 'react-router-dom';
import { useOrg } from '../contexts/OrgContext';
import { useAuth } from '../contexts/AuthContext';
import { getAuditLog, type AuditLogEntry, type AuditLogParams } from '../api/client';
import Button from '../components/common/Button';
import AiKeyManager from '../components/common/AiKeyManager';
import SsoSettings from '../components/settings/SsoSettings';
import styles from './SettingsPage.module.css';

const BASE_URL = (import.meta as any).env?.VITE_API_BASE_URL ?? 'http://localhost:5000';

const ACTION_LABELS: Record<string, string> = {
  member_added: 'Member Added',
  member_removed: 'Member Removed',
  role_changed: 'Role Changed',
  workspace_access_granted: 'Workspace Access Granted',
  workspace_access_revoked: 'Workspace Access Revoked',
  permissions_updated: 'Permissions Updated',
  org_role_changed: 'Org Role Changed',
};

const ACTION_OPTIONS = ['', 'member_added', 'member_removed', 'role_changed', 'workspace_access_granted', 'workspace_access_revoked', 'permissions_updated', 'org_role_changed'];

interface OrgDetail { id: string; name: string; slug: string; createdAt?: string; }

const OrgSettingsPage: React.FC = () => {
  const { selectedOrg } = useOrg();
  const { user } = useAuth();
  const [org, setOrg] = useState<OrgDetail | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [name, setName] = useState('');
  const [slug, setSlug] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [success, setSuccess] = useState(false);

  // Audit log state
  const [auditEntries, setAuditEntries] = useState<AuditLogEntry[]>([]);
  const [auditTotal, setAuditTotal] = useState(0);
  const [auditPage, setAuditPage] = useState(1);
  const [auditLoading, setAuditLoading] = useState(false);
  const [auditAction, setAuditAction] = useState('');
  const [auditSearch, setAuditSearch] = useState('');

  const isAdmin = user?.orgRole === 'admin';

  useEffect(() => {
    if (!selectedOrg) { setLoading(false); return; }
    const fetchOrg = async () => {
      setLoading(true);
      try {
        const token = localStorage.getItem('auth_token');
        const res = await fetch(`${BASE_URL}/api/v1/organizations/${selectedOrg}`, {
          headers: { 'Authorization': token ? `Bearer ${token}` : '', 'X-Organization-Id': selectedOrg },
        });
        if (res.ok) { const data = await res.json(); setOrg(data); setName(data.name); setSlug(data.slug); }
      } catch { }
      setLoading(false);
    };
    fetchOrg();
  }, [selectedOrg]);

  const fetchAuditLog = async (page = 1) => {
    if (!selectedOrg || !isAdmin) return;
    setAuditLoading(true);
    try {
      const params: AuditLogParams = { page, pageSize: 20 };
      if (auditAction) params.action = auditAction;
      const data = await getAuditLog(selectedOrg, params);
      setAuditEntries(data.items);
      setAuditTotal(data.total);
      setAuditPage(data.page);
    } catch { }
    setAuditLoading(false);
  };

  useEffect(() => { if (isAdmin && selectedOrg) fetchAuditLog(1); }, [isAdmin, selectedOrg, auditAction]);

  const handleSave = async () => {
    if (!selectedOrg || !isAdmin) return;
    setSaving(true); setError(null); setSuccess(false);
    try {
      const token = localStorage.getItem('auth_token');
      const res = await fetch(`${BASE_URL}/api/v1/organizations/${selectedOrg}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json', 'Authorization': token ? `Bearer ${token}` : '', 'X-Organization-Id': selectedOrg },
        body: JSON.stringify({ name, slug }),
      });
      const data = await res.json();
      if (!res.ok) { setError(data.error ?? 'Failed to update'); setSaving(false); return; }
      setOrg(data); setSuccess(true);
      setTimeout(() => setSuccess(false), 3000);
    } catch (err: any) { setError(err?.message ?? 'Failed to update'); }
    setSaving(false);
  };

  const filteredEntries = auditSearch
    ? auditEntries.filter(e =>
        (e.actorName ?? '').toLowerCase().includes(auditSearch.toLowerCase()) ||
        (e.targetUserName ?? '').toLowerCase().includes(auditSearch.toLowerCase()) ||
        (e.teamName ?? '').toLowerCase().includes(auditSearch.toLowerCase())
      )
    : auditEntries;

  const totalPages = Math.ceil(auditTotal / 20);

  if (loading) return <div className={styles.page}><div className={styles.loading}>Loading...</div></div>;

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <h1 className={styles.title}>Organization Settings</h1>
      </div>

      <div className={styles.section}>
        <div className={styles.sectionHeader}>
          <h2 className={styles.sectionTitle}>General</h2>
          <p className={styles.sectionDesc}>{isAdmin ? 'Manage your organization name and slug.' : 'View your organization details.'}</p>
        </div>
        <div className={styles.form}>
          <div className={styles.formGroup}>
            <label>Organization Name</label>
            <input className={styles.input} value={name} onChange={e => setName(e.target.value)} disabled={!isAdmin} placeholder="Organization name" />
          </div>
          <div className={styles.formGroup}>
            <label>Slug</label>
            <input className={styles.input} value={slug} onChange={e => setSlug(e.target.value.toLowerCase().replace(/[^a-z0-9-]/g, ''))} disabled={!isAdmin} placeholder="org-slug" />
            <span className={styles.hint}>Lowercase letters, numbers, and hyphens only (3-50 chars)</span>
          </div>
          {org?.createdAt && (
            <div className={styles.formGroup}>
              <label>Created</label>
              <input className={styles.input} value={new Date(org.createdAt).toLocaleDateString()} disabled />
            </div>
          )}
          {error && <div className={styles.formError}>⚠ {error}</div>}
          {success && <div style={{ color: 'var(--color-success)', fontSize: 'var(--font-size-sm)' }}>Settings saved.</div>}
          {isAdmin && (
            <div className={styles.formActions}>
              <Button variant="primary" size="sm" onClick={handleSave} loading={saving}>Save Changes</Button>
            </div>
          )}
        </div>
      </div>

      {isAdmin && (
        <div className={styles.section} style={{ marginTop: 'var(--space-5)' }}>
          <div className={styles.sectionHeader}>
            <h2 className={styles.sectionTitle}>AI Configuration</h2>
            <p className={styles.sectionDesc}>The company's AI keys. The infrastructure agent uses them for this organization's workspaces before any server-wide key. In AI chat, a member's personal key is used first. Keys are validated on save, stored encrypted and never shown again.</p>
          </div>
          <AiKeyManager scope="organization" />
        </div>
      )}

      {isAdmin && (
        <div className={styles.section} style={{ marginTop: 'var(--space-5)' }}>
          <div className={styles.sectionHeader}>
            <h2 className={styles.sectionTitle}>SSO Configuration</h2>
            <p className={styles.sectionDesc}>Configure SAML 2.0 or OpenID Connect single sign-on, user auto-provisioning, and identity provider group-to-team mappings for your organization.</p>
          </div>
          <SsoSettings orgId={selectedOrg} canEdit={isAdmin} />
        </div>
      )}

      {isAdmin && (
        <div className={styles.section} style={{ marginTop: 'var(--space-5)' }}>
          <div className={styles.sectionHeader}>
            <h2 className={styles.sectionTitle}>Audit Log</h2>
            <p className={styles.sectionDesc}>Track all permission and access changes in your organization.</p>
            <p className={styles.sectionDesc}>
              <Link to="../audit">Open the full audit trail →</Link>
            </p>
          </div>
          <div style={{ display: 'flex', gap: 'var(--space-3)', marginBottom: 'var(--space-3)', flexWrap: 'wrap' }}>
            <select
              className={styles.input}
              style={{ maxWidth: 220 }}
              value={auditAction}
              onChange={e => { setAuditAction(e.target.value); setAuditPage(1); }}
            >
              <option value="">All Actions</option>
              {ACTION_OPTIONS.filter(Boolean).map(a => (
                <option key={a} value={a}>{ACTION_LABELS[a] ?? a}</option>
              ))}
            </select>
            <input
              className={styles.input}
              style={{ maxWidth: 220 }}
              placeholder="Search user/team name..."
              value={auditSearch}
              onChange={e => setAuditSearch(e.target.value)}
            />
          </div>
          {auditLoading ? (
            <div className={styles.loading}>Loading audit log...</div>
          ) : filteredEntries.length === 0 ? (
            <div className={styles.empty}>No audit log entries found.</div>
          ) : (
            <>
              <div style={{ display: 'flex', flexDirection: 'column', gap: 0, border: '1px solid var(--border-color)', borderRadius: 'var(--radius-lg)', overflow: 'hidden' }}>
                <div style={{ display: 'grid', gridTemplateColumns: '160px 1fr 1fr 1fr auto', gap: 'var(--space-2)', padding: 'var(--space-2) var(--space-3)', background: 'var(--surface-bg)', fontSize: 10, fontWeight: 600, color: 'var(--text-muted)', textTransform: 'uppercase', letterSpacing: '0.05em', borderBottom: '1px solid var(--border-color)' }}>
                  <span>Action</span><span>Actor</span><span>Target</span><span>Details</span><span>Time</span>
                </div>
                {filteredEntries.map(e => (
                  <div key={e.id} style={{ display: 'grid', gridTemplateColumns: '160px 1fr 1fr 1fr auto', gap: 'var(--space-2)', padding: 'var(--space-2) var(--space-3)', borderBottom: '1px solid var(--border-color)', fontSize: 'var(--font-size-xs)', alignItems: 'center' }}>
                    <span style={{ fontWeight: 600, color: 'var(--accent)' }}>{ACTION_LABELS[e.action] ?? e.action}</span>
                    <span style={{ color: 'var(--text-primary)' }}>{e.actorName}</span>
                    <span style={{ color: 'var(--text-secondary)' }}>
                      {e.targetUserName && <span>{e.targetUserName}</span>}
                      {e.teamName && <span> · {e.teamName}</span>}
                      {e.workspaceName && <span> · {e.workspaceName}</span>}
                    </span>
                    <span style={{ color: 'var(--text-muted)', fontSize: 10 }}>{e.details ? (() => { try { const d = JSON.parse(e.details); return Object.entries(d).map(([k, v]) => `${k}: ${v}`).join(', '); } catch { return e.details; } })() : '—'}</span>
                    <span style={{ color: 'var(--text-muted)', fontSize: 10, whiteSpace: 'nowrap' }}>{new Date(e.timestamp).toLocaleString()}</span>
                  </div>
                ))}
              </div>
              {totalPages > 1 && (
                <div style={{ display: 'flex', justifyContent: 'center', gap: 'var(--space-2)', marginTop: 'var(--space-3)' }}>
                  <button className={styles.actionBtn} disabled={auditPage <= 1} onClick={() => fetchAuditLog(auditPage - 1)}>← Prev</button>
                  <span style={{ fontSize: 'var(--font-size-xs)', color: 'var(--text-muted)', padding: 'var(--space-1)' }}>Page {auditPage} of {totalPages}</span>
                  <button className={styles.actionBtn} disabled={auditPage >= totalPages} onClick={() => fetchAuditLog(auditPage + 1)}>Next →</button>
                </div>
              )}
            </>
          )}
        </div>
      )}
    </div>
  );
};

export default OrgSettingsPage;
