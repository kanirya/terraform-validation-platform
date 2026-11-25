import React, { useState, useEffect } from 'react';
import { useDrift } from '../../hooks/useDrift';
import Button from '../common/Button';
import styles from './DriftSettings.module.css';

interface Props { workspaceId: string; }

const DriftSettings: React.FC<Props> = ({ workspaceId }) => {
  const { schedule, updateSchedule, triggerCheck, updating, checking } = useDrift(workspaceId);
  const [enabled, setEnabled] = useState(false);
  const [interval, setInterval] = useState(24);

  useEffect(() => {
    if (schedule.data) { setEnabled(schedule.data.enabled); setInterval(schedule.data.intervalHours); }
  }, [schedule.data]);

  const handleSave = () => updateSchedule({ enabled, intervalHours: interval });

  if (schedule.isLoading) return <div className={styles.section}>Loading drift settings...</div>;

  return (
    <div className={styles.section}>
      <h3 className={styles.title}>Drift Detection</h3>
      <p className={styles.desc}>Automatically detect when real infrastructure drifts from the Terraform state.</p>
      <div className={styles.row}>
        <label className={styles.label}>Enable drift detection</label>
        <button onClick={() => setEnabled(!enabled)} className={styles.toggle} style={{ background: enabled ? '#22c55e' : 'rgba(255,255,255,0.1)' }} aria-pressed={enabled} aria-label="Toggle drift detection">
          <div className={styles.toggleDot} style={{ left: enabled ? 21 : 3 }} />
        </button>
      </div>
      {enabled && (
        <div className={styles.row}>
          <label className={styles.label} htmlFor="drift-interval">Check interval</label>
          <select id="drift-interval" className={styles.select} value={interval} onChange={e => setInterval(Number(e.target.value))}>
            <option value={1}>Every hour</option>
            <option value={6}>Every 6 hours</option>
            <option value={12}>Every 12 hours</option>
            <option value={24}>Every 24 hours</option>
          </select>
        </div>
      )}
      <div className={styles.actions}>
        <Button variant="primary" size="sm" onClick={handleSave} loading={updating}>Save</Button>
        <Button variant="secondary" size="sm" onClick={() => triggerCheck()} loading={checking}>Check Now</Button>
      </div>
      {schedule.data?.lastRunAt && <p className={styles.meta}>Last checked: {new Date(schedule.data.lastRunAt).toLocaleString()}</p>}
    </div>
  );
};

export default DriftSettings;
