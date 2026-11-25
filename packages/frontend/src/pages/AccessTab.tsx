import React, { useState, useEffect, useCallback } from 'react';
import {
  listTeams, getTeam, type TeamDto, type TeamDetail,
  getAvailableTeamsForWorkspace, assignTeamWorkspace,
  updateWorkspaceAccess, revokeWorkspaceAccess,
} from '../api/client';
import { useQueryClient } from '@tanstack/react-query';
import styles from './AccessTab.module.css';

interface AssignedTeam {
  teamId: string;
  teamName: string;
  accessLevel: string;
  canPlan: boolean;
  canApply: boolean;
  canDestroy: boolean;
  canManageVariables: boolean;
  canManageSettings: boolean;
  canDelete: boolean;
}

interface AvailableTeam {
  id: string;
  name: string;
  description?: string;
  memberCount: number;
}

const PERM_FLAGS = [
  { key: 'canPlan', label: 'Plan' },
  { key: 'canApply', label: 'Apply' },
  { key: 'canDestroy', label: 'Destroy' },
  { key: 'canManageVariables', label: 'Vars' },
  { key: 'canManageSettings', label: 'Settings' },
  { key: 'canDelete', label: 'Delete' },
] as const;

const AccessTab: React.FC<{ workspaceId: string; orgId: string }> = ({ workspaceId, orgId }) => {
  const queryClient = useQueryClient();
  const [assigned, setAssigned] = useState<AssignedTeam[]>([]);
  const [available, setAvailable] = useState<AvailableTeam[]>([]);
  const [loading, setLoading] = useState(true);
  const [showDropdown, setShowDropdown] = useState(false);

  const fetchData = useCallback(async () => {
    setLoading(true);
    try {
      const allTeams = await listTeams(orgId);
      // For each team, fetch detail to get workspace access info
      const details = await Promise.all(allTeams.map(t => getTeam(t.id).catch(() => null)));
      const assignedList: AssignedTeam[] = [];
      for (const detail of details) {
        if (!detail) continue;
        const ws = detail.workspaces.find((w: any) => w.workspaceId === workspaceId);
        if (ws) {
          assignedList.push({
            teamId: detail.id, teamName: detail.name,
            accessLevel: ws.accessLevel, canPlan: ws.canPlan, canApply: ws.canApply,
            canDestroy: ws.canDestroy, canManageVariables: ws.canManageVariables,
            canManageSettings: ws.canManageSettings, canDelete: ws.canDelete,
          });
        }
      }
      setAssigned(assignedList);

      // Fetch available teams
      try {
        setAvailable(await getAvailableTeamsForWorkspace(workspaceId));
      } catch { setAvailable([]); }
    } catch { /* ignore */ }
    setLoading(false);
  }, [workspaceId, orgId]);

  useEffect(() => { fetchData(); }, [fetchData]);

  const handleAdd = async (teamId: string) => {
    setShowDropdown(false);
    try {
      await assignTeamWorkspace(teamId, { workspaceId, accessLevel: 'read', canPlan: true });
      await fetchData();
      queryClient.invalidateQueries({ queryKey: ['workspace-permissions', workspaceId] });
    } catch { /* ignore */ }
  };

  const handleRemove = async (teamId: string) => {
    if (!confirm('Remove this team\'s access to this workspace?')) return;
    try {
      await revokeWorkspaceAccess(teamId, workspaceId);
      await fetchData();
      queryClient.invalidateQueries({ queryKey: ['workspace-permissions', workspaceId] });
    } catch { /* ignore */ }
  };

  const handleUpdate = async (teamId: string, field: string, value: any) => {
    // Optimistic update
    setAssigned(prev => prev.map(t => t.teamId === teamId ? { ...t, [field]: value } : t));
    try {
      await updateWorkspaceAccess(teamId, workspaceId, { [field]: value });
      queryClient.invalidateQueries({ queryKey: ['workspace-permissions', workspaceId] });
    } catch {
      // Rollback on error
      await fetchData();
    }
  };

  if (loading) return <div className={styles.loading}>Loading access data...</div>;

  return (
    <div className={styles.container}>
      <div className={styles.toolbar}>
        <span className={styles.toolbarTitle}>{assigned.length} team{assigned.length !== 1 ? 's' : ''} assigned</span>
        <div className={styles.addDropdown}>
          <button className={styles.addBtn} onClick={() => setShowDropdown(!showDropdown)}>+ Add Team</button>
          {showDropdown && (
            <div className={styles.dropdownMenu}>
              {available.length === 0 ? (
                <div className={styles.dropdownEmpty}>No available teams</div>
              ) : available.map(t => (
                <div key={t.id} className={styles.dropdownItem} onClick={() => handleAdd(t.id)}>
                  <span className={styles.dropdownItemName}>{t.name}</span>
                  <span className={styles.dropdownItemMeta}>{t.memberCount} members{t.description ? ` · ${t.description}` : ''}</span>
                </div>
              ))}
            </div>
          )}
        </div>
      </div>

      {assigned.length === 0 ? (
        <div className={styles.empty}>No teams have access to this workspace yet.</div>
      ) : (
        <div className={styles.teamList}>
          {assigned.map(t => (
            <div key={t.teamId} className={styles.teamRow}>
              <span className={styles.teamName}>{t.teamName}</span>
              <select
                className={styles.levelSelect}
                value={t.accessLevel}
                onChange={e => handleUpdate(t.teamId, 'accessLevel', e.target.value)}
              >
                <option value="read">Read</option>
                <option value="plan">Plan</option>
                <option value="write">Write</option>
                <option value="admin">Admin</option>
              </select>
              <div className={styles.permToggles}>
                {PERM_FLAGS.map(f => (
                  <label key={f.key} className={styles.toggleLabel}>
                    <input
                      type="checkbox"
                      checked={(t as any)[f.key]}
                      onChange={e => handleUpdate(t.teamId, f.key, e.target.checked)}
                    />
                    <span className={styles.toggleDot}><span className={styles.toggleThumb} /></span>
                    {f.label}
                  </label>
                ))}
              </div>
              <button className={styles.removeBtn} onClick={() => handleRemove(t.teamId)}>Remove</button>
            </div>
          ))}
        </div>
      )}
    </div>
  );
};

export default AccessTab;
