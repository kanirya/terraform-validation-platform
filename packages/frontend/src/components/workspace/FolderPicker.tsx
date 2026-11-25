import React, { useState, useEffect, useCallback } from 'react';
import { browseFilesystem, type FilesystemEntry } from '../../api/client';
import Button from '../common/Button';
import styles from './FolderPicker.module.css';

interface FolderPickerProps {
  onSelect: (path: string) => void;
  initialPath?: string;
}

const FolderPicker: React.FC<FolderPickerProps> = ({ onSelect, initialPath }) => {
  const [currentPath, setCurrentPath] = useState(initialPath ?? '');
  const [entries, setEntries] = useState<FilesystemEntry[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const fetchEntries = useCallback(async (path: string) => {
    setLoading(true);
    setError(null);
    try {
      const data = await browseFilesystem(path || undefined);
      setEntries(data.filter((e) => e.type === 'Directory'));
      if (!path && data.length > 0) {
        // Derive root from first entry's parent
        const first = data[0].fullPath;
        const parent = first.substring(0, first.lastIndexOf('/')) || first.substring(0, first.lastIndexOf('\\'));
        if (parent) setCurrentPath(parent);
      }
    } catch (err: any) {
      const msg = err?.message ?? 'Failed to browse filesystem';
      if (msg.includes('403')) {
        setError('Access denied: this path is outside the allowed directories.');
      } else if (msg.includes('404')) {
        setError('Directory not found.');
      } else {
        setError(msg);
      }
      setEntries([]);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    fetchEntries(currentPath);
  }, [currentPath, fetchEntries]);

  const navigateTo = (path: string) => {
    setCurrentPath(path);
  };

  const pathSegments = currentPath.split(/[/\\]/).filter(Boolean);

  return (
    <div className={styles.container}>
      <nav className={styles.breadcrumb} aria-label="Directory breadcrumb">
        <button
          className={styles.breadcrumbBtn}
          onClick={() => navigateTo('')}
          type="button"
        >
          Root
        </button>
        {pathSegments.map((seg, i) => {
          const segPath = pathSegments.slice(0, i + 1).join('/');
          const isLast = i === pathSegments.length - 1;
          return (
            <React.Fragment key={segPath}>
              <span className={styles.breadcrumbSep}>/</span>
              {isLast ? (
                <span className={styles.breadcrumbCurrent}>{seg}</span>
              ) : (
                <button
                  className={styles.breadcrumbBtn}
                  onClick={() => navigateTo(segPath)}
                  type="button"
                >
                  {seg}
                </button>
              )}
            </React.Fragment>
          );
        })}
      </nav>

      {loading && <div className={styles.loading}>Loading…</div>}
      {error && <div className={styles.error} role="alert">{error}</div>}

      {!loading && !error && (
        <ul className={styles.list} role="listbox" aria-label="Directories">
          {entries.length === 0 ? (
            <li className={styles.loading}>No subdirectories found</li>
          ) : (
            entries.map((entry) => (
              <li
                key={entry.fullPath}
                className={styles.entry}
                onClick={() => navigateTo(entry.fullPath)}
                onKeyDown={(e) => { if (e.key === 'Enter') navigateTo(entry.fullPath); }}
                role="option"
                aria-selected={false}
                tabIndex={0}
              >
                <span className={styles.entryIcon} aria-hidden="true">📁</span>
                {entry.name}
              </li>
            ))
          )}
        </ul>
      )}

      <div className={styles.actions}>
        <Button
          variant="primary"
          size="sm"
          onClick={() => onSelect(currentPath)}
          disabled={!currentPath}
        >
          Select This Folder
        </Button>
      </div>
    </div>
  );
};

export default FolderPicker;
