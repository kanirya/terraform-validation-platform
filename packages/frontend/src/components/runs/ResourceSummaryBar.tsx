import React from 'react';
import styles from './ResourceSummaryBar.module.css';

interface ResourceSummaryBarProps {
  creates: number;
  updates: number;
  destroys: number;
}

const ResourceSummaryBar: React.FC<ResourceSummaryBarProps> = ({ creates, updates, destroys }) => (
  <div className={styles.bar} aria-label="Resource change summary">
    <div className={styles.segment}>
      <span className={`${styles.dot} ${styles.create}`} />
      +{creates} to create
    </div>
    <div className={styles.segment}>
      <span className={`${styles.dot} ${styles.update}`} />
      ~{updates} to update
    </div>
    <div className={styles.segment}>
      <span className={`${styles.dot} ${styles.destroy}`} />
      -{destroys} to destroy
    </div>
  </div>
);

export default ResourceSummaryBar;
