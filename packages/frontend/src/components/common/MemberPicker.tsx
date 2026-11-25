import React, { useState, useEffect } from 'react';
import { getAvailableTeamMembers, type AvailableMember } from '../../api/client';
import styles from './MemberPicker.module.css';

interface MemberPickerProps {
  teamId: string;
  onSelect: (userId: string) => void;
  onClose: () => void;
}

const MemberPicker: React.FC<MemberPickerProps> = ({ teamId, onSelect, onClose }) => {
  const [members, setMembers] = useState<AvailableMember[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(false);
  const [search, setSearch] = useState('');

  const fetchMembers = async () => {
    setLoading(true);
    setError(false);
    try {
      setMembers(await getAvailableTeamMembers(teamId));
    } catch {
      setError(true);
    }
    setLoading(false);
  };

  useEffect(() => { fetchMembers(); }, [teamId]);

  const filtered = members.filter(m => {
    const q = search.toLowerCase();
    return m.fullName.toLowerCase().includes(q) || m.email.toLowerCase().includes(q);
  });

  return (
    <>
      <div className={styles.overlay} onClick={onClose} />
      <div className={styles.container}>
        <input
          className={styles.search}
          placeholder="Search members..."
          value={search}
          onChange={e => setSearch(e.target.value)}
          autoFocus
        />
        <div className={styles.list}>
          {loading ? (
            <div className={styles.empty}>Loading...</div>
          ) : error ? (
            <div className={styles.error}>
              Failed to load members
              <br />
              <button className={styles.retry} onClick={fetchMembers}>Retry</button>
            </div>
          ) : filtered.length === 0 ? (
            <div className={styles.empty}>{search ? 'No matches' : 'No eligible members'}</div>
          ) : (
            filtered.map(m => (
              <div key={m.userId} className={styles.item} onClick={() => onSelect(m.userId)}>
                <span className={styles.itemName}>{m.fullName}</span>
                <span className={styles.itemMeta}>{m.email} · {m.orgRole}</span>
              </div>
            ))
          )}
        </div>
      </div>
    </>
  );
};

export default MemberPicker;
