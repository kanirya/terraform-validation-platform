import React from 'react';
import styles from './EditorTabs.module.css';

interface Tab {
  path: string;
  label: string;
  isDirty: boolean;
}

interface EditorTabsProps {
  tabs: Tab[];
  activeTab: string | null;
  onSelectTab: (path: string) => void;
  onCloseTab: (path: string) => void;
}

function getFileIcon(filename: string): string {
  const ext = filename.split('.').pop()?.toLowerCase();
  switch (ext) {
    case 'tf':
    case 'tfvars':
      return '⚡';
    case 'json':
      return '{}';
    case 'yaml':
    case 'yml':
      return '📋';
    case 'md':
      return '📝';
    case 'sh':
    case 'bash':
      return '⌘';
    case 'ts':
    case 'tsx':
      return 'TS';
    case 'js':
    case 'jsx':
      return 'JS';
    case 'py':
      return '🐍';
    case 'css':
      return '🎨';
    case 'html':
      return '🌐';
    default:
      return '📄';
  }
}

const EditorTabs: React.FC<EditorTabsProps> = ({ tabs, activeTab, onSelectTab, onCloseTab }) => {
  if (tabs.length === 0) return null;

  const handleMouseDown = (e: React.MouseEvent, path: string) => {
    // Middle-click to close
    if (e.button === 1) {
      e.preventDefault();
      onCloseTab(path);
    }
  };

  const handleClose = (e: React.MouseEvent, path: string) => {
    e.stopPropagation();
    onCloseTab(path);
  };

  return (
    <div className={styles.tabBar}>
      {tabs.map((tab) => (
        <div
          key={tab.path}
          className={`${styles.tab} ${tab.path === activeTab ? styles.tabActive : ''}`}
          onClick={() => onSelectTab(tab.path)}
          onMouseDown={(e) => handleMouseDown(e, tab.path)}
          title={tab.path}
        >
          <span className={styles.tabIcon}>{getFileIcon(tab.label)}</span>
          <span className={styles.tabLabel}>{tab.label}</span>
          {tab.isDirty && <span className={styles.tabDirty} />}
          <button
            className={styles.tabClose}
            onClick={(e) => handleClose(e, tab.path)}
            title="Close"
          >
            ×
          </button>
        </div>
      ))}
    </div>
  );
};

export default EditorTabs;
