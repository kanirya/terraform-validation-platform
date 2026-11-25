import React, { useState, useRef, useEffect, useCallback, useMemo } from 'react';
import { useVirtualizer } from '@tanstack/react-virtual';
import styles from './FileTree.module.css';

interface FileNode {
  name: string;
  path: string;
  type: 'file' | 'directory';
  children?: FileNode[];
}

interface FileTreeProps {
  nodes: FileNode[];
  activeFile: string | null;
  onSelectFile: (path: string) => void;
  onCreateFile: (dirPath: string, name: string) => void;
  onCreateFolder: (dirPath: string, name: string) => void;
  onDeleteFile: (path: string) => void;
  onRenameFile: (oldPath: string, newPath: string) => void;
  modifiedFiles: Set<string>;
}

interface ContextMenuState {
  x: number;
  y: number;
  node: FileNode | null;
  isRoot: boolean;
}

interface NewItemState {
  parentPath: string;
  type: 'file' | 'folder';
}

/**
 * A single row in the flattened, virtualized file tree. FileTree is a nested tree; to virtualize it
 * we flatten the currently-visible nodes (respecting expand/collapse state and indentation depth)
 * into a linear array of rows. Row 0 is the first visible row, and each row's absolute index into
 * this array is the stable key used to resolve a clicked row back to its node — mirroring how a
 * non-virtualized `items.map((item, i) => ...)` render would resolve selection (Requirement 12.5).
 */
export type FileTreeRow =
  | { kind: 'node'; node: FileNode; depth: number }
  | { kind: 'new-item'; parentPath: string; itemType: 'file' | 'folder'; depth: number };

/** Directories first, then files, each alphabetical — matches the original render order. */
function sortNodes(items: FileNode[]): FileNode[] {
  return items.slice().sort((a, b) => {
    if (a.type !== b.type) return a.type === 'directory' ? -1 : 1;
    return a.name.localeCompare(b.name);
  });
}

/**
 * Pure flattening of the tree into the linear, virtualization-ready row list. Only expanded
 * directories contribute their children, so the flat list is exactly the set of rows the
 * non-virtualized tree would have rendered, in the same top-to-bottom order (Requirements 12.1,
 * 12.3). The optional "new item" input row is inserted at the top of its parent's children, exactly
 * where the non-virtualized tree rendered it. Extracted as a pure function so the row-index → item
 * mapping stays correct and is independently testable.
 */
export function flattenVisibleNodes(
  nodes: FileNode[],
  expanded: Set<string>,
  newItem: NewItemState | null
): FileTreeRow[] {
  const rows: FileTreeRow[] = [];

  const walk = (items: FileNode[], depth: number, parentPath: string) => {
    if (newItem && newItem.parentPath === parentPath) {
      rows.push({ kind: 'new-item', parentPath, itemType: newItem.type, depth });
    }
    for (const node of sortNodes(items)) {
      rows.push({ kind: 'node', node, depth });
      if (node.type === 'directory' && expanded.has(node.path)) {
        walk(node.children ?? [], depth + 1, node.path);
      }
    }
  };

  walk(nodes, 0, '');
  return rows;
}

function getFileIcon(name: string, type: 'file' | 'directory', isExpanded?: boolean): string {
  if (type === 'directory') return isExpanded ? '📂' : '📁';
  const ext = name.split('.').pop()?.toLowerCase();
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
    case 'lock':
      return '🔒';
    default:
      return '📄';
  }
}

/** Estimated fixed row height (px) matching `.node` / `.newItemInput` line height. */
const ROW_HEIGHT = 22;

const FileTree: React.FC<FileTreeProps> = ({
  nodes,
  activeFile,
  onSelectFile,
  onCreateFile,
  onCreateFolder,
  onDeleteFile,
  onRenameFile,
  modifiedFiles,
}) => {
  const [expanded, setExpanded] = useState<Set<string>>(new Set());
  const [contextMenu, setContextMenu] = useState<ContextMenuState | null>(null);
  const [renamingPath, setRenamingPath] = useState<string | null>(null);
  const [renameValue, setRenameValue] = useState('');
  const [newItem, setNewItem] = useState<NewItemState | null>(null);
  const renameInputRef = useRef<HTMLInputElement>(null);
  const newItemInputRef = useRef<HTMLInputElement>(null);
  const parentRef = useRef<HTMLDivElement>(null);

  // Close context menu on outside click
  useEffect(() => {
    const handleClick = () => setContextMenu(null);
    if (contextMenu) {
      document.addEventListener('click', handleClick);
      return () => document.removeEventListener('click', handleClick);
    }
  }, [contextMenu]);

  // Focus rename input
  useEffect(() => {
    if (renamingPath && renameInputRef.current) {
      renameInputRef.current.focus();
      renameInputRef.current.select();
    }
  }, [renamingPath]);

  // Focus new item input
  useEffect(() => {
    if (newItem && newItemInputRef.current) {
      newItemInputRef.current.focus();
    }
  }, [newItem]);

  const toggleExpand = useCallback((path: string) => {
    setExpanded((prev) => {
      const next = new Set(prev);
      if (next.has(path)) next.delete(path);
      else next.add(path);
      return next;
    });
  }, []);

  const handleContextMenu = (e: React.MouseEvent, node: FileNode | null, isRoot: boolean) => {
    e.preventDefault();
    e.stopPropagation();
    setContextMenu({ x: e.clientX, y: e.clientY, node, isRoot });
  };

  const handleNewFile = () => {
    const parentPath = contextMenu?.node
      ? contextMenu.node.type === 'directory'
        ? contextMenu.node.path
        : contextMenu.node.path.split('/').slice(0, -1).join('/') || ''
      : '';
    if (contextMenu?.node?.type === 'directory') {
      setExpanded((prev) => new Set([...prev, contextMenu.node!.path]));
    }
    setNewItem({ parentPath, type: 'file' });
    setContextMenu(null);
  };

  const handleNewFolder = () => {
    const parentPath = contextMenu?.node
      ? contextMenu.node.type === 'directory'
        ? contextMenu.node.path
        : contextMenu.node.path.split('/').slice(0, -1).join('/') || ''
      : '';
    if (contextMenu?.node?.type === 'directory') {
      setExpanded((prev) => new Set([...prev, contextMenu.node!.path]));
    }
    setNewItem({ parentPath, type: 'folder' });
    setContextMenu(null);
  };

  const handleRenameStart = () => {
    if (contextMenu?.node) {
      setRenamingPath(contextMenu.node.path);
      setRenameValue(contextMenu.node.name);
    }
    setContextMenu(null);
  };

  const handleRenameSubmit = (node: FileNode) => {
    if (renameValue.trim() && renameValue !== node.name) {
      const parentPath = node.path.split('/').slice(0, -1).join('/');
      const newPath = parentPath ? `${parentPath}/${renameValue.trim()}` : renameValue.trim();
      onRenameFile(node.path, newPath);
    }
    setRenamingPath(null);
    setRenameValue('');
  };

  const handleDelete = () => {
    if (contextMenu?.node) {
      const confirmed = window.confirm(`Delete "${contextMenu.node.name}"?`);
      if (confirmed) onDeleteFile(contextMenu.node.path);
    }
    setContextMenu(null);
  };

  const handleNewItemSubmit = (value: string) => {
    if (!newItem || !value.trim()) {
      setNewItem(null);
      return;
    }
    if (newItem.type === 'file') {
      onCreateFile(newItem.parentPath, value.trim());
    } else {
      onCreateFolder(newItem.parentPath, value.trim());
    }
    setNewItem(null);
  };

  // Flatten the currently-visible tree into a linear row list, then virtualize it so only rows near
  // the viewport are rendered (Requirements 12.1, 12.3, 12.4). Selection is resolved through the
  // virtual item's ABSOLUTE index into `rows`, preserving identical behavior (Requirement 12.5).
  const rows = useMemo(
    () => flattenVisibleNodes(nodes, expanded, newItem),
    [nodes, expanded, newItem]
  );

  const rowVirtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => parentRef.current,
    estimateSize: () => ROW_HEIGHT,
    overscan: 12,
  });

  const renderNodeRow = (node: FileNode, depth: number): React.ReactNode => {
    const isDir = node.type === 'directory';
    const isExpanded = expanded.has(node.path);
    const isActive = node.path === activeFile;
    const isModified = modifiedFiles.has(node.path);
    const isRenaming = renamingPath === node.path;

    return (
      <div
        className={`${styles.node} ${isActive ? styles.nodeActive : ''}`}
        style={{ '--depth': depth } as React.CSSProperties}
        onClick={() => {
          if (isDir) toggleExpand(node.path);
          else onSelectFile(node.path);
        }}
        onDoubleClick={() => {
          if (!isDir) {
            setRenamingPath(node.path);
            setRenameValue(node.name);
          }
        }}
        onContextMenu={(e) => handleContextMenu(e, node, false)}
      >
        {isDir && <span className={styles.chevron}>{isExpanded ? '▼' : '▶'}</span>}
        <span className={styles.nodeIcon}>{getFileIcon(node.name, node.type, isExpanded)}</span>
        {isRenaming ? (
          <input
            ref={renameInputRef}
            className={styles.renameInput}
            value={renameValue}
            onChange={(e) => setRenameValue(e.target.value)}
            onBlur={() => handleRenameSubmit(node)}
            onKeyDown={(e) => {
              if (e.key === 'Enter') handleRenameSubmit(node);
              if (e.key === 'Escape') {
                setRenamingPath(null);
                setRenameValue('');
              }
            }}
            onClick={(e) => e.stopPropagation()}
          />
        ) : (
          <span className={styles.nodeName}>{node.name}</span>
        )}
        {isModified && <span className={styles.modifiedDot} />}
      </div>
    );
  };

  const renderNewItemRow = (
    parentPath: string,
    itemType: 'file' | 'folder',
    depth: number
  ): React.ReactNode => (
    <div className={styles.newItemInput} style={{ '--depth': depth } as React.CSSProperties}>
      <input
        ref={newItemInputRef}
        className={styles.newItemInputField}
        placeholder={itemType === 'file' ? 'filename...' : 'folder name...'}
        onBlur={(e) => handleNewItemSubmit(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === 'Enter') handleNewItemSubmit((e.target as HTMLInputElement).value);
          if (e.key === 'Escape') setNewItem(null);
        }}
      />
    </div>
  );

  return (
    <div
      ref={parentRef}
      className={styles.tree}
      onContextMenu={(e) => handleContextMenu(e, null, true)}
    >
      {/* Virtualized rows: a full-height spacer establishes the scroll range while only the rows
          near the viewport are mounted and absolutely positioned by their measured offset. */}
      <div style={{ height: `${rowVirtualizer.getTotalSize()}px`, position: 'relative', width: '100%' }}>
        {rowVirtualizer.getVirtualItems().map((virtualRow) => {
          // Resolve the row from its ABSOLUTE index into the flattened list (never a local window
          // position) so selection is identical to a non-virtualized render (Requirement 12.5).
          const row = rows[virtualRow.index];
          if (!row) return null;
          return (
            <div
              key={virtualRow.key}
              data-index={virtualRow.index}
              style={{
                position: 'absolute',
                top: 0,
                left: 0,
                width: '100%',
                transform: `translateY(${virtualRow.start}px)`,
              }}
            >
              {row.kind === 'node'
                ? renderNodeRow(row.node, row.depth)
                : renderNewItemRow(row.parentPath, row.itemType, row.depth)}
            </div>
          );
        })}
      </div>

      {/* Context Menu */}
      {contextMenu && (
        <div
          className={styles.contextMenu}
          style={{ left: contextMenu.x, top: contextMenu.y }}
          onClick={(e) => e.stopPropagation()}
        >
          <div className={styles.contextMenuItem} onClick={handleNewFile}>
            New File
          </div>
          <div className={styles.contextMenuItem} onClick={handleNewFolder}>
            New Folder
          </div>
          {contextMenu.node && (
            <>
              <div className={styles.contextMenuDivider} />
              <div className={styles.contextMenuItem} onClick={handleRenameStart}>
                Rename
              </div>
              <div className={styles.contextMenuItem} onClick={handleDelete}>
                Delete
              </div>
            </>
          )}
        </div>
      )}
    </div>
  );
};

export default FileTree;
