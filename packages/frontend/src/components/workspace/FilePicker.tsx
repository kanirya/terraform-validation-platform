import React, { useState, useEffect } from 'react';
import { browseFilesystem, type FilesystemEntry } from '../../api/client';
import Button from '../common/Button';
import styles from './FilePicker.module.css';

interface FilePickerProps {
  directoryPath: string;
  extensionFilter: string;
  onSelect: (path: string) => void;
}

function formatBytes(bytes: number | null): string {
  if (bytes === null || bytes === 0) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB'];
  const i = Math.floor(Math.log(bytes) / Math.log(1024));
  return `${(bytes / Math.pow(1024, i)).toFixed(i > 0 ? 1 : 0)} ${units[i]}`;
}

const FilePicker: React.FC<FilePickerProps> = ({ directoryPath, extensionFilter, onSelect }) => {
  const [entries, setEntries] = useState<FilesystemEntry[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    const fetch = async () => {
      setLoading(true);
      setError(null);
      setSelected(null);
      try {
        const data = await browseFilesystem(directoryPath, extensionFilter);
        if (!cancelled) {
          setEntries(data.filter((e) => e.type === 'File'));
        }
      } catch (err: any) {
        if (!cancelled) {
          setError(err?.message ?? 'Failed to load files');
          setEntries([]);
        }
      } finally {
        if (!cancelled) setLoading(false);
      }
    };
    fetch();
    return () => { cancelled = true; };
  }, [directoryPath, extensionFilter]);

  return (
    <div className={styles.container}>
      {loading && <div className={styles.loading}>Loading files…</div>}
      {error && <div className={styles.error} role="alert">{error}</div>}

      {!loading && !error && (
        <ul className={styles.list} role="listbox" aria-label="Files">
          {entries.length === 0 ? (
            <li className={styles.loading}>No matching files found</li>
          ) : (
            entries.map((entry) => (
              <li
                key={entry.fullPath}
                className={`${styles.entry} ${selected === entry.fullPath ? styles.entrySelected : ''}`}
                onClick={() => setSelected(entry.fullPath)}
                onKeyDown={(e) => { if (e.key === 'Enter') setSelected(entry.fullPath); }}
                role="option"
                aria-selected={selected === entry.fullPath}
                tabIndex={0}
              >
                <span className={styles.entryLeft}>
                  <span className={styles.entryIcon} aria-hidden="true">📄</span>
                  {entry.name}
                </span>
                <span className={styles.entrySize}>{formatBytes(entry.sizeBytes)}</span>
              </li>
            ))
          )}
        </ul>
      )}

      <div className={styles.actions}>
        <Button
          variant="primary"
          size="sm"
          onClick={() => selected && onSelect(selected)}
          disabled={!selected}
        >
          Select File
        </Button>
      </div>
    </div>
  );
};

export default FilePicker;
