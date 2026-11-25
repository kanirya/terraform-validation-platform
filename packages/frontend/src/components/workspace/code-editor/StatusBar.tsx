import React from 'react';
import styles from './StatusBar.module.css';
import type { LspStatus } from './lspClient';

interface StatusBarProps {
  filePath: string | null;
  line: number;
  col: number;
  language: string;
  isDirty: boolean;
  saving: boolean;
  /** Language-server connection status. When omitted, no LSP indicator is shown. */
  lspStatus?: LspStatus;
}

const StatusBar: React.FC<StatusBarProps> = ({
  filePath,
  line,
  col,
  language,
  isDirty,
  saving,
  lspStatus,
}) => {
  const getSaveStatus = () => {
    if (saving) return <span>Saving...</span>;
    if (isDirty) return <span className={styles.saveDot}>Modified ●</span>;
    return <span>Saved ✓</span>;
  };

  const getLspStatus = () => {
    switch (lspStatus) {
      case 'connecting':
        return <span className={styles.statusItem} title="Connecting to terraform-ls">◌ LSP…</span>;
      case 'connected':
        return <span className={styles.statusItem} title="terraform-ls connected">◉ LSP</span>;
      case 'language-server-unavailable':
        return (
          <span
            className={styles.statusItem}
            title="Language server unavailable — editing and saving still work"
          >
            ⚠ LSP unavailable
          </span>
        );
      default:
        return null;
    }
  };

  return (
    <div className={styles.statusBar}>
      <div className={styles.statusLeft}>
        <span>⎇</span>
        <span className={styles.filePath}>{filePath ?? 'No file open'}</span>
      </div>
      <div className={styles.spacer} />
      <div className={styles.statusRight}>
        {getLspStatus()}
        <span className={styles.statusItem}>Ln {line}, Col {col}</span>
        <span className={styles.statusItem}>{language || 'Plain Text'}</span>
        <span className={styles.statusItem}>UTF-8</span>
        <span className={styles.saveStatus}>{getSaveStatus()}</span>
      </div>
    </div>
  );
};

export default StatusBar;
