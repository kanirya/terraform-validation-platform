import React, { useState, useEffect } from 'react';
import { listTeams, type TeamDto } from '../../api/client';
import styles from './TeamPicker.module.css';

interface TeamPickerProps {
  excludeTeamIds: string[];
  orgId: string;
  onSelect: (teamId: string) => void;
  onClose: () => void;
}

const TeamPicker: React.FC<TeamPickerProps> = ({ excludeTeamIds, orgId, onSelect, onClose }) => {
  const [teams, setTeams] = useState<TeamDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState('');

  useEffect(() => {
    (async () => {
      setLoading(true);
      try {
        const all = await listTeams(orgId);
        setTeams(all.filter(t => !excludeTeamIds.includes(t.id)));
      } catch { setTeams([]); }
      setLoading(false);
    })();
  }, [orgId, excludeTeamIds]);

  const filtered = teams.filter(t => t.name.toLowerCase().includes(search.toLowerCase()));

  return (
    <>
      <div className={styles.overlay} onClick={onClose} />
      <div className={styles.container}>
        <input
          className={styles.search}
          placeholder="Search teams..."
          value={search}
          onChange={e => setSearch(e.target.value)}
          autoFocus
        />
        <div className={styles.list}>
          {loading ? (
            <div className={styles.empty}>Loading...</div>
          ) : filtered.length === 0 ? (
            <div className={styles.empty}>{search ? 'No matches' : 'No available teams'}</div>
          ) : (
            filtered.map(t => (
              <div key={t.id} className={styles.item} onClick={() => onSelect(t.id)}>
                <span className={styles.itemName}>{t.name}</span>
                <span className={styles.itemMeta}>{t.memberCount} members · {t.workspaceCount} workspaces</span>
              </div>
            ))
          )}
        </div>
      </div>
    </>
  );
};

export default TeamPicker;
