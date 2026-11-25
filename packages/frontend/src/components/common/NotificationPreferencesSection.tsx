import React, { useState, useEffect } from 'react';
import { getNotificationPreferences, updateNotificationPreferences } from '../../api/client';
import styles from './NotificationPreferencesSection.module.css';

const EVENT_TYPES: { key: string; label: string; description: string }[] = [
  { key: 'run:started', label: 'Run Started', description: 'When a Terraform run begins execution' },
  { key: 'run:completed', label: 'Run Completed', description: 'When a Terraform run finishes successfully' },
  { key: 'run:failed', label: 'Run Failed', description: 'When a Terraform run fails or times out' },
  { key: 'apply:completed', label: 'Apply Completed', description: 'When a Terraform apply operation completes' },
  { key: 'workspace:locked', label: 'Workspace Locked', description: 'When a workspace is locked' },
  { key: 'workspace:unlocked', label: 'Workspace Unlocked', description: 'When a workspace is unlocked' },
];

const NotificationPreferencesSection: React.FC = () => {
  const [prefs, setPrefs] = useState<Record<string, boolean>>({});
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    (async () => {
      try {
        const data = await getNotificationPreferences();
        setPrefs(data);
      } catch {
        // Default all to true if fetch fails
        const defaults: Record<string, boolean> = {};
        EVENT_TYPES.forEach((e) => { defaults[e.key] = true; });
        setPrefs(defaults);
      }
      setLoading(false);
    })();
  }, []);

  const handleToggle = async (key: string) => {
    const newValue = !prefs[key];
    const updated = { ...prefs, [key]: newValue };
    setPrefs(updated);
    setError(null);
    try {
      await updateNotificationPreferences(updated);
    } catch {
      // Revert on failure
      setPrefs((prev) => ({ ...prev, [key]: !newValue }));
      setError('Failed to update preference');
    }
  };

  return (
    <div className={styles.section}>
      <div className={styles.sectionHeader}>
        <h2 className={styles.sectionTitle}>Notification Preferences</h2>
        <p className={styles.sectionDesc}>Choose which events generate in-app notifications for you.</p>
      </div>
      {error && <div className={styles.error}>⚠ {error}</div>}
      {loading ? (
        <div className={styles.loading}>Loading...</div>
      ) : (
        <div className={styles.prefList}>
          {EVENT_TYPES.map((evt) => (
            <div key={evt.key} className={styles.prefRow}>
              <div>
                <div className={styles.prefLabel}>{evt.label}</div>
                <div className={styles.prefDesc}>{evt.description}</div>
              </div>
              <label className={styles.toggle}>
                <input
                  type="checkbox"
                  className={styles.toggleInput}
                  checked={prefs[evt.key] !== false}
                  onChange={() => handleToggle(evt.key)}
                />
                <span className={styles.toggleSlider} />
              </label>
            </div>
          ))}
        </div>
      )}
    </div>
  );
};

export default NotificationPreferencesSection;
