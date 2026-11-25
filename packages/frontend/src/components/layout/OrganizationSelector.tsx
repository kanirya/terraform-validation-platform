import React from 'react';
import styles from './OrganizationSelector.module.css';

interface OrganizationSelectorProps {
  collapsed?: boolean;
}

const OrganizationSelector: React.FC<OrganizationSelectorProps> = ({ collapsed }) => {
  return (
    <div className={styles.container}>
      <div className={styles.brand}>
        <span className={styles.logo}>◆</span>
        {!collapsed && <span className={styles.brandName}>Terraform Platform</span>}
      </div>
    </div>
  );
};

export default OrganizationSelector;
