import React, { useEffect, useMemo, useState } from 'react';
import {
  getSsoConfig,
  updateSsoConfig,
  testSsoConfig,
  getGroupMappings,
  createGroupMapping,
  deleteGroupMapping,
  REDACTED_SECRET,
  type SsoConfigDto,
  type SsoProtocol,
  type GroupMappingDto,
  type SsoTestResult,
} from '../../api/sso';
import { listTeams, type TeamDto } from '../../api/teams';
import Button from '../common/Button';
import styles from './SsoSettings.module.css';

const DEFAULT_CONFIG: SsoConfigDto = {
  protocol: 'saml',
  enabled: false,
  autoProvisioningEnabled: true,
  defaultRole: 'member',
  samlEmailAttribute: 'email',
  samlFirstNameAttribute: 'firstName',
  samlLastNameAttribute: 'lastName',
  samlGroupsAttribute: 'groups',
  oidcScopes: 'openid profile email groups',
};

interface SsoSettingsProps {
  /** Organization id used to scope the team list for group mappings. */
  orgId?: string;
  /** When false, all inputs are read-only (non-admin view). Defaults to true. */
  canEdit?: boolean;
}

/**
 * SSO configuration UI (Requirements 18.1, 18.2, 18.8, 19.1, 19.2, 20.3, 21.1).
 *
 * Renders the SAML/OIDC provider configuration form, the auto-provisioning toggle,
 * a test-connection action, and the IDP-group-to-team mapping manager. Used both by
 * the organization settings page and the dedicated SSO route.
 */
const SsoSettings: React.FC<SsoSettingsProps> = ({ orgId, canEdit = true }) => {
  const [config, setConfig] = useState<SsoConfigDto>(DEFAULT_CONFIG);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [testing, setTesting] = useState(false);
  const [testResult, setTestResult] = useState<SsoTestResult | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  const [teams, setTeams] = useState<TeamDto[]>([]);
  const [mappings, setMappings] = useState<GroupMappingDto[]>([]);
  const [newGroup, setNewGroup] = useState('');
  const [newTeam, setNewTeam] = useState('');
  const [mapError, setMapError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    Promise.allSettled([getSsoConfig(), getGroupMappings(), listTeams(orgId)]).then(results => {
      if (cancelled) return;
      const [cfgRes, mapRes, teamRes] = results;
      if (cfgRes.status === 'fulfilled' && cfgRes.value) {
        setConfig({ ...DEFAULT_CONFIG, ...cfgRes.value });
      }
      if (mapRes.status === 'fulfilled') setMappings(mapRes.value);
      if (teamRes.status === 'fulfilled') setTeams(teamRes.value);
      setLoading(false);
    });
    return () => { cancelled = true; };
  }, [orgId]);

  const teamName = useMemo(() => {
    const byId = new Map(teams.map(t => [t.id, t.name]));
    return (id: string, fallback?: string | null) => byId.get(id) ?? fallback ?? id;
  }, [teams]);

  const update = <K extends keyof SsoConfigDto>(key: K, value: SsoConfigDto[K]) => {
    setConfig(prev => ({ ...prev, [key]: value }));
    setSaved(false);
  };

  const handleSave = async () => {
    setSaving(true); setError(null); setSaved(false); setTestResult(null);
    try {
      const result = await updateSsoConfig(config);
      setConfig({ ...DEFAULT_CONFIG, ...result });
      setSaved(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save SSO configuration');
    } finally {
      setSaving(false);
    }
  };

  const handleTest = async () => {
    setTesting(true); setTestResult(null); setError(null);
    try {
      setTestResult(await testSsoConfig(config));
    } catch (err) {
      setTestResult({ success: false, message: err instanceof Error ? err.message : 'Test failed' });
    } finally {
      setTesting(false);
    }
  };

  const handleAddMapping = async () => {
    if (!newGroup.trim() || !newTeam) { setMapError('Enter an IDP group name and select a team.'); return; }
    setMapError(null);
    try {
      const created = await createGroupMapping(newGroup.trim(), newTeam);
      setMappings(prev => [...prev, created]);
      setNewGroup(''); setNewTeam('');
    } catch (err) {
      setMapError(err instanceof Error ? err.message : 'Failed to create mapping');
    }
  };

  const handleDeleteMapping = async (id: string) => {
    try {
      await deleteGroupMapping(id);
      setMappings(prev => prev.filter(m => m.id !== id));
    } catch (err) {
      setMapError(err instanceof Error ? err.message : 'Failed to delete mapping');
    }
  };

  if (loading) return <div className={styles.loading}>Loading SSO configuration…</div>;

  const isSaml = config.protocol === 'saml';

  return (
    <div className={styles.wrapper}>
      {/* Enable + protocol */}
      <div className={styles.toggleRow}>
        <input
          type="checkbox"
          id="sso-enabled"
          checked={config.enabled}
          disabled={!canEdit}
          onChange={e => update('enabled', e.target.checked)}
        />
        <label htmlFor="sso-enabled" className={styles.toggleText}>
          <span className={styles.toggleTitle}>Enable SSO</span>
          <span className={styles.toggleDesc}>When enabled, a "Sign in with SSO" button appears on the login page.</span>
        </label>
      </div>

      <div className={styles.formGroup}>
        <label>Protocol</label>
        <div className={styles.protocolToggle}>
          {(['saml', 'oidc'] as SsoProtocol[]).map(p => (
            <button
              key={p}
              type="button"
              className={`${styles.protoBtn} ${config.protocol === p ? styles.protoActive : ''}`}
              disabled={!canEdit}
              onClick={() => update('protocol', p)}
            >
              {p === 'saml' ? 'SAML 2.0' : 'OpenID Connect'}
            </button>
          ))}
        </div>
      </div>

      {/* Protocol-specific configuration */}
      {isSaml ? (
        <div className={styles.form}>
          <p className={styles.subhead}>SAML 2.0 Configuration</p>
          <div className={styles.formGroup}>
            <label>Entity ID</label>
            <input className={styles.input} disabled={!canEdit} value={config.samlEntityId ?? ''}
              onChange={e => update('samlEntityId', e.target.value)} placeholder="https://idp.example.com/entity" />
          </div>
          <div className={styles.formGroup}>
            <label>SSO URL</label>
            <input className={styles.input} disabled={!canEdit} value={config.samlSsoUrl ?? ''}
              onChange={e => update('samlSsoUrl', e.target.value)} placeholder="https://idp.example.com/sso" />
          </div>
          <div className={styles.formGroup}>
            <label>X.509 Signing Certificate</label>
            <textarea className={styles.textarea} disabled={!canEdit} value={config.samlCertificate ?? ''}
              onChange={e => update('samlCertificate', e.target.value)}
              placeholder="-----BEGIN CERTIFICATE-----&#10;...&#10;-----END CERTIFICATE-----" />
            {config.samlCertificate === REDACTED_SECRET && (
              <span className={styles.hint}>A certificate is stored. Paste a new one to replace it.</span>
            )}
          </div>

          <p className={styles.subhead}>Attribute Mappings</p>
          <p className={styles.desc}>Map SAML assertion attributes to platform user fields.</p>
          <div className={styles.grid2}>
            <div className={styles.formGroup}>
              <label>Email attribute</label>
              <input className={styles.input} disabled={!canEdit} value={config.samlEmailAttribute ?? ''}
                onChange={e => update('samlEmailAttribute', e.target.value)} placeholder="email" />
            </div>
            <div className={styles.formGroup}>
              <label>Groups attribute</label>
              <input className={styles.input} disabled={!canEdit} value={config.samlGroupsAttribute ?? ''}
                onChange={e => update('samlGroupsAttribute', e.target.value)} placeholder="groups" />
            </div>
            <div className={styles.formGroup}>
              <label>First name attribute</label>
              <input className={styles.input} disabled={!canEdit} value={config.samlFirstNameAttribute ?? ''}
                onChange={e => update('samlFirstNameAttribute', e.target.value)} placeholder="firstName" />
            </div>
            <div className={styles.formGroup}>
              <label>Last name attribute</label>
              <input className={styles.input} disabled={!canEdit} value={config.samlLastNameAttribute ?? ''}
                onChange={e => update('samlLastNameAttribute', e.target.value)} placeholder="lastName" />
            </div>
          </div>
        </div>
      ) : (
        <div className={styles.form}>
          <p className={styles.subhead}>OpenID Connect Configuration</p>
          <div className={styles.formGroup}>
            <label>Client ID</label>
            <input className={styles.input} disabled={!canEdit} value={config.oidcClientId ?? ''}
              onChange={e => update('oidcClientId', e.target.value)} placeholder="platform-client-id" />
          </div>
          <div className={styles.formGroup}>
            <label>Client Secret</label>
            <input className={styles.input} type="password" disabled={!canEdit}
              value={config.oidcClientSecret ?? ''}
              onChange={e => update('oidcClientSecret', e.target.value)}
              placeholder={config.oidcClientSecret === REDACTED_SECRET ? '•••••••• (stored)' : 'client secret'} />
            {config.oidcClientSecret === REDACTED_SECRET && (
              <span className={styles.hint}>Leave unchanged to keep the stored secret.</span>
            )}
          </div>
          <div className={styles.formGroup}>
            <label>Issuer URL</label>
            <input className={styles.input} disabled={!canEdit} value={config.oidcIssuerUrl ?? ''}
              onChange={e => update('oidcIssuerUrl', e.target.value)} placeholder="https://idp.example.com" />
          </div>
          <div className={styles.formGroup}>
            <label>Scopes</label>
            <input className={styles.input} disabled={!canEdit} value={config.oidcScopes ?? ''}
              onChange={e => update('oidcScopes', e.target.value)} placeholder="openid profile email groups" />
            <span className={styles.hint}>Space-separated OIDC scopes.</span>
          </div>
        </div>
      )}

      {/* Auto-provisioning */}
      <div className={styles.toggleRow}>
        <input
          type="checkbox"
          id="sso-autoprov"
          checked={config.autoProvisioningEnabled}
          disabled={!canEdit}
          onChange={e => update('autoProvisioningEnabled', e.target.checked)}
        />
        <label htmlFor="sso-autoprov" className={styles.toggleText}>
          <span className={styles.toggleTitle}>Auto-provisioning</span>
          <span className={styles.toggleDesc}>Automatically create accounts for new users on their first SSO login. When off, unknown users are rejected.</span>
        </label>
      </div>

      {canEdit && (
        <div className={styles.actions}>
          <Button variant="primary" size="sm" onClick={handleSave} loading={saving}>Save Configuration</Button>
          <Button variant="secondary" size="sm" onClick={handleTest} loading={testing}>Test Connection</Button>
          {saved && <span className={styles.result + ' ' + styles.resultOk}>Saved.</span>}
          {error && <span className={styles.result + ' ' + styles.resultErr}>{error}</span>}
        </div>
      )}

      {testResult && (
        <div className={`${styles.result} ${testResult.success ? styles.resultOk : styles.resultErr}`}>
          {testResult.success ? '✓ ' : '✗ '}{testResult.message ?? (testResult.success ? 'Connection successful' : 'Connection failed')}
          {testResult.details && testResult.details.length > 0 && (
            <ul className={styles.resultDetails}>
              {testResult.details.map((d, i) => <li key={i}>{d}</li>)}
            </ul>
          )}
        </div>
      )}

      <hr className={styles.divider} />

      {/* Group mappings (Req 21.1) */}
      <div>
        <p className={styles.subhead}>Group Mappings</p>
        <p className={styles.desc}>Map identity provider groups to platform teams. Members are synchronized on each SSO login.</p>
        <div className={styles.mappings}>
          {mappings.length === 0 ? (
            <div className={styles.empty}>No group mappings configured.</div>
          ) : (
            <table className={styles.mapTable}>
              <thead>
                <tr><th>IDP Group</th><th>Platform Team</th>{canEdit && <th aria-label="actions" />}</tr>
              </thead>
              <tbody>
                {mappings.map(m => (
                  <tr key={m.id}>
                    <td>{m.idpGroupName}</td>
                    <td>{teamName(m.teamId, m.team?.name)}</td>
                    {canEdit && (
                      <td style={{ textAlign: 'right' }}>
                        <button className={styles.delBtn} onClick={() => handleDeleteMapping(m.id)}>Remove</button>
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          )}

          {canEdit && (
            <>
              <div className={styles.mapAdd}>
                <div className={styles.formGroup}>
                  <label>IDP group name</label>
                  <input className={styles.input} value={newGroup} onChange={e => setNewGroup(e.target.value)} placeholder="engineering" />
                </div>
                <div className={styles.formGroup}>
                  <label>Team</label>
                  <select className={styles.select} value={newTeam} onChange={e => setNewTeam(e.target.value)}>
                    <option value="">Select a team…</option>
                    {teams.map(t => <option key={t.id} value={t.id}>{t.name}</option>)}
                  </select>
                </div>
                <Button variant="secondary" size="sm" onClick={handleAddMapping} disabled={!newGroup.trim() || !newTeam}>Add Mapping</Button>
              </div>
              {mapError && <span className={styles.result + ' ' + styles.resultErr}>{mapError}</span>}
            </>
          )}
        </div>
      </div>
    </div>
  );
};

export default SsoSettings;
