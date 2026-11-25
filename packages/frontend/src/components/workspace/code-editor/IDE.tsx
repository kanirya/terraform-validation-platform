import React, { useState, useEffect, useCallback, useMemo, useRef } from 'react';
import { DiffEditor } from '@monaco-editor/react';
import type { editor as MonacoEditorNS } from 'monaco-editor';
import { Allotment } from 'allotment';
import 'allotment/dist/style.css';
import { fetchApi } from '../../../api/http';
import { getValidateDiagnostics } from '../../../api/editor';
import Modal from '../../common/Modal';
import MonacoEditor from './MonacoEditor';
import FileTree from './FileTree';
import EditorTabs from './EditorTabs';
import StatusBar from './StatusBar';
import CommandPalette from './CommandPalette';
import ContentSearchPanel from './ContentSearchPanel';
import ProblemsPanel from './ProblemsPanel';
import Terminal from './Terminal';
import { SettingsProvider, useEditorSettings } from './SettingsProvider';
import { EDITOR_KEYMAPS } from './editorSettings';
import { applyAiDiffDecision } from './aiDiff';
import { rankFuzzy } from './quickOpen';
import { buildCommandRegistry } from './commandPaletteCore';
import type { LspStatus } from './lspClient';
import type { Diagnostic } from './DiagnosticsStore';
import styles from './IDE.module.css';

/**
 * Default sidebar width (px) applied when no persisted layout exists for the user
 * (Requirement 9.5). Bounds mirror the previous manual-resize clamp (150–500px).
 */
const DEFAULT_SIDEBAR_WIDTH = 260;
const MIN_SIDEBAR_WIDTH = 150;
const MAX_SIDEBAR_WIDTH = 500;

/** Layout key under which the sidebar pane size is persisted via the SettingsProvider. */
const SIDEBAR_LAYOUT_KEY = 'sidebar';

/**
 * Default/min heights (px) for the bottom panel region that hosts the integrated Terminal and the
 * Problems panel, plus the layout key under which its height is persisted (Requirement 9.4).
 */
const DEFAULT_BOTTOM_PANEL_HEIGHT = 220;
const MIN_BOTTOM_PANEL_HEIGHT = 100;
const BOTTOM_PANEL_LAYOUT_KEY = 'bottomPanel';

/** Which bottom panel (if any) is currently visible. */
type BottomPanel = 'terminal' | 'problems' | null;

/** Theme options offered by the Settings dialog (registered `terraform-dark` + Monaco built-ins). */
const THEME_OPTIONS: ReadonlyArray<{ value: string; label: string }> = [
  { value: 'terraform-dark', label: 'Terraform Dark' },
  { value: 'vs-dark', label: 'Dark (Visual Studio)' },
  { value: 'vs', label: 'Light (Visual Studio)' },
  { value: 'hc-black', label: 'High Contrast Dark' },
];

// Types
interface FileNode {
  name: string;
  path: string;
  type: 'file' | 'directory';
  size?: number;
  modified?: string;
  children?: FileNode[];
}

interface OpenTab {
  path: string;
  label: string;
  content: string;
  originalContent: string;
  isDirty: boolean;
  language: string;
}

interface DiffResult {
  original: string;
  modified: string;
  description: string;
}

interface IDEProps {
  workspaceId: string;
  workspaceName: string;
}

// Flatten file tree for quick search
function flattenTree(nodes: FileNode[]): FileNode[] {
  const result: FileNode[] = [];
  const walk = (items: FileNode[]) => {
    for (const item of items) {
      if (item.type === 'file') result.push(item);
      if (item.children) walk(item.children);
    }
  };
  walk(nodes);
  return result;
}

const IDEContent: React.FC<IDEProps> = ({ workspaceId, workspaceName }) => {
  // Persisted per-user layout (Requirements 9.3, 9.4). `layout` is the size map restored from the
  // SettingsProvider; `updateLayout` persists the updated map for the user. `settings`/`updateSettings`
  // back the Editor Settings dialog (Requirement 11.1, 11.2).
  const { layout, updateLayout, settings, updateSettings } = useEditorSettings();

  // Restore the persisted sidebar width once on open, falling back to the default when absent
  // (Requirements 9.4, 9.5). Captured on first render so subsequent persistence (or server sync)
  // doesn't remount/resize the panes mid-session.
  const restoredSidebarWidth = useRef(
    typeof layout[SIDEBAR_LAYOUT_KEY] === 'number' ? layout[SIDEBAR_LAYOUT_KEY] : DEFAULT_SIDEBAR_WIDTH
  );

  // Restore the persisted bottom-panel height once on open (Requirements 9.4, 9.5).
  const restoredBottomHeight = useRef(
    typeof layout[BOTTOM_PANEL_LAYOUT_KEY] === 'number'
      ? layout[BOTTOM_PANEL_LAYOUT_KEY]
      : DEFAULT_BOTTOM_PANEL_HEIGHT
  );

  // State
  const [fileTree, setFileTree] = useState<FileNode[]>([]);
  const [openTabs, setOpenTabs] = useState<OpenTab[]>([]);
  const [activeTabPath, setActiveTabPath] = useState<string | null>(null);
  const [sidebarPanel, setSidebarPanel] = useState<'files' | 'search' | 'ai'>('files');
  const [cursorLine, setCursorLine] = useState(1);
  const [cursorCol, setCursorCol] = useState(1);
  const [saving, setSaving] = useState(false);
  const [quickOpenVisible, setQuickOpenVisible] = useState(false);
  const [quickOpenQuery, setQuickOpenQuery] = useState('');
  const [commandPaletteVisible, setCommandPaletteVisible] = useState(false);
  const [aiPrompt, setAiPrompt] = useState('');
  const [aiLoading, setAiLoading] = useState(false);
  const [aiDiff, setAiDiff] = useState<DiffResult | null>(null);
  const [treeLoading, setTreeLoading] = useState(true);
  // `terraform validate` diagnostics for the workspace, merged into the Problems panel alongside
  // the LSP diagnostics via its `extraDiagnostics` prop (Requirement 19.3).
  const [validateDiagnostics, setValidateDiagnostics] = useState<Diagnostic[]>([]);
  // Language-server connection status, surfaced in the StatusBar (Requirement 1.11).
  const [lspStatus, setLspStatus] = useState<LspStatus | undefined>(undefined);
  // Which bottom panel (Terminal / Problems) is currently open, toggled from the activity bar
  // and Command Palette (Requirements 2.3, 3.1, 8.6).
  const [bottomPanel, setBottomPanel] = useState<BottomPanel>(null);
  // Editor Settings dialog visibility (Requirements 8.6, 11.1).
  const [settingsOpen, setSettingsOpen] = useState(false);
  // Pending cursor navigation for the shared `openFileAt`; bumped on each request so repeat
  // navigations to the same position still fire in MonacoEditor (Requirements 2.3, 6.4).
  const [revealPosition, setRevealPosition] = useState<{ line: number; column: number; nonce: number } | null>(null);

  const quickOpenInputRef = useRef<HTMLInputElement>(null);
  // The mounted Monaco editor instance, used to run editor actions (e.g. format-document).
  const editorInstanceRef = useRef<MonacoEditorNS.IStandaloneCodeEditor | null>(null);
  const revealNonceRef = useRef(0);

  const activeTab = openTabs.find((t) => t.path === activeTabPath) ?? null;

  // Refs for stable callbacks (avoid stale closures in Monaco + global keydown)
  const activeTabRef = useRef(activeTab);
  const openTabsRef = useRef(openTabs);
  const activeTabPathRef = useRef(activeTabPath);
  useEffect(() => { activeTabRef.current = activeTab; }, [activeTab]);
  useEffect(() => { openTabsRef.current = openTabs; }, [openTabs]);
  useEffect(() => { activeTabPathRef.current = activeTabPath; }, [activeTabPath]);

  // Load file tree
  const loadFileTree = useCallback(async () => {
    try {
      setTreeLoading(true);
      const data = await fetchApi<FileNode[]>(`/api/v1/workspaces/${workspaceId}/code/files`);
      setFileTree(data);
    } catch (err) {
      console.error('Failed to load file tree:', err);
    } finally {
      setTreeLoading(false);
    }
  }, [workspaceId]);

  useEffect(() => {
    loadFileTree();
  }, [loadFileTree]);

  // Fetch `terraform validate` diagnostics for the workspace and feed them to the Problems panel
  // (Requirement 19.3). When validate cannot run the endpoint answers 422 with a typed `{ error }`
  // body; `fetchApi` rejects in that case, so we simply clear the extra diagnostics — the panel
  // keeps rendering the LSP set and nothing crashes (Requirement 19.5).
  const refreshValidateDiagnostics = useCallback(async () => {
    try {
      const data = await getValidateDiagnostics(workspaceId);
      setValidateDiagnostics(data.diagnostics ?? []);
    } catch (err) {
      console.warn('terraform validate unavailable:', err);
      setValidateDiagnostics([]);
    }
  }, [workspaceId]);

  useEffect(() => {
    refreshValidateDiagnostics();
  }, [refreshValidateDiagnostics]);

  // Focus quick open input when visible
  useEffect(() => {
    if (quickOpenVisible && quickOpenInputRef.current) {
      quickOpenInputRef.current.focus();
    }
  }, [quickOpenVisible]);

  // Open a file
  const handleOpenFile = useCallback(async (path: string) => {
    // If already open, just switch to it
    const existing = openTabsRef.current.find((t) => t.path === path);
    if (existing) {
      setActiveTabPath(path);
      return;
    }

    try {
      const data = await fetchApi<{ content: string; path: string; language: string }>(
        `/api/v1/workspaces/${workspaceId}/code/file?path=${encodeURIComponent(path)}`
      );
      const label = path.split('/').pop() ?? path;
      const newTab: OpenTab = {
        path: data.path,
        label,
        content: data.content,
        originalContent: data.content,
        isDirty: false,
        language: data.language ?? 'plaintext',
      };
      setOpenTabs((prev) => (prev.some((t) => t.path === data.path) ? prev : [...prev, newTab]));
      setActiveTabPath(data.path);
    } catch (err) {
      console.error('Failed to open file:', err);
    }
  }, [workspaceId]);

  // Save file (uses ref to always get current tab)
  const handleSave = useCallback(async () => {
    const tab = activeTabRef.current;
    if (!tab || !tab.isDirty) return;
    try {
      setSaving(true);
      await fetchApi(`/api/v1/workspaces/${workspaceId}/code/file`, {
        method: 'PUT',
        body: JSON.stringify({ path: tab.path, content: tab.content }),
      });
      setOpenTabs((prev) =>
        prev.map((t) =>
          t.path === tab.path
            ? { ...t, isDirty: false, originalContent: t.content }
            : t
        )
      );
      // Saved content can change validity, so refresh the validate diagnostics (Requirement 19.3).
      refreshValidateDiagnostics();
    } catch (err) {
      console.error('Failed to save file:', err);
    } finally {
      setSaving(false);
    }
  }, [workspaceId, refreshValidateDiagnostics]);

  // Close tab
  const handleCloseTab = useCallback((path: string) => {
    const tab = openTabs.find((t) => t.path === path);
    if (tab?.isDirty) {
      const confirmed = window.confirm(
        `"${tab.label}" has unsaved changes. Close without saving?`
      );
      if (!confirmed) return;
    }
    setOpenTabs((prev) => prev.filter((t) => t.path !== path));
    if (activeTabPath === path) {
      const remaining = openTabs.filter((t) => t.path !== path);
      setActiveTabPath(remaining.length > 0 ? remaining[remaining.length - 1].path : null);
    }
  }, [openTabs, activeTabPath]);

  // Editor content change
  const handleEditorChange = useCallback((value: string) => {
    if (!activeTabPathRef.current) return;
    const path = activeTabPathRef.current;
    setOpenTabs((prev) =>
      prev.map((t) =>
        t.path === path
          ? { ...t, content: value, isDirty: value !== t.originalContent }
          : t
      )
    );
  }, []);

  // Cursor change
  const handleCursorChange = useCallback((line: number, col: number) => {
    setCursorLine(line);
    setCursorCol(col);
  }, []);

  // Store the mounted editor instance so Command Palette actions (format-document) can run.
  const handleEditorMount = useCallback((editor: MonacoEditorNS.IStandaloneCodeEditor) => {
    editorInstanceRef.current = editor;
  }, []);

  // Shared navigation used by the Problems panel and Content Search: open the referenced file and
  // move the editor cursor to (line, column) (Requirements 2.3, 6.4). `column` defaults to 1 for
  // callers (e.g. content search) that only know the line.
  const openFileAt = useCallback(
    async (path: string, line: number, column = 1) => {
      await handleOpenFile(path);
      revealNonceRef.current += 1;
      setRevealPosition({ line, column, nonce: revealNonceRef.current });
    },
    [handleOpenFile]
  );

  // Toggle a bottom panel: selecting the active one hides the region, otherwise switches to it.
  const toggleBottomPanel = useCallback((panel: Exclude<BottomPanel, null>) => {
    setBottomPanel((cur) => (cur === panel ? null : panel));
  }, []);

  // Keep a ref of the current bottom panel so the (stable) drag-end handler can skip persisting
  // sizes while the region is collapsed.
  const bottomPanelRef = useRef(bottomPanel);
  useEffect(() => { bottomPanelRef.current = bottomPanel; }, [bottomPanel]);

  // Stable ref for save (avoids stale closures in event listener)
  const handleSaveRef = useRef(handleSave);
  useEffect(() => { handleSaveRef.current = handleSave; }, [handleSave]);

  const handleCloseTabRef = useRef(handleCloseTab);
  useEffect(() => { handleCloseTabRef.current = handleCloseTab; }, [handleCloseTab]);

  // Global keyboard shortcuts
  useEffect(() => {
    const handleKeyDown = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key === 's') {
        e.preventDefault();
        e.stopPropagation();
        handleSaveRef.current();
      }
      if ((e.ctrlKey || e.metaKey) && e.key === 'w') {
        e.preventDefault();
        const path = activeTabPathRef.current;
        if (path) handleCloseTabRef.current(path);
      }
      // Ctrl+Shift+P opens the Command Palette — a DISTINCT surface from Ctrl+P Quick Open
      // (Requirements 8.1, 8.2). Checked before Quick Open since Shift changes `e.key` to 'P'.
      if ((e.ctrlKey || e.metaKey) && e.shiftKey && (e.key === 'P' || e.key === 'p')) {
        e.preventDefault();
        setCommandPaletteVisible((v) => !v);
        return;
      }
      if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key === 'p') {
        e.preventDefault();
        setQuickOpenVisible((v) => !v);
        setQuickOpenQuery('');
      }
      if (e.key === 'Escape') {
        setQuickOpenVisible(false);
      }
    };
    window.addEventListener('keydown', handleKeyDown, true);
    return () => window.removeEventListener('keydown', handleKeyDown, true);
  }, []);

  // Create file
  const handleCreateFile = useCallback(async (dirPath: string, name: string) => {
    const filePath = dirPath ? `${dirPath}/${name}` : name;
    try {
      await fetchApi(`/api/v1/workspaces/${workspaceId}/code/file`, {
        method: 'POST',
        body: JSON.stringify({ path: filePath, content: '' }),
      });
      await loadFileTree();
      handleOpenFile(filePath);
    } catch (err) {
      console.error('Failed to create file:', err);
    }
  }, [workspaceId, loadFileTree, handleOpenFile]);

  // Create folder
  const handleCreateFolder = useCallback(async (dirPath: string, name: string) => {
    const folderPath = dirPath ? `${dirPath}/${name}` : name;
    try {
      await fetchApi(`/api/v1/workspaces/${workspaceId}/code/folder`, {
        method: 'POST',
        body: JSON.stringify({ path: folderPath }),
      });
      await loadFileTree();
    } catch (err) {
      console.error('Failed to create folder:', err);
    }
  }, [workspaceId, loadFileTree]);

  // Delete file
  const handleDeleteFile = useCallback(async (path: string) => {
    try {
      await fetchApi(`/api/v1/workspaces/${workspaceId}/code/file?path=${encodeURIComponent(path)}`, {
        method: 'DELETE',
      });
      // Close tab if open
      setOpenTabs((prev) => prev.filter((t) => t.path !== path));
      if (activeTabPath === path) {
        const remaining = openTabs.filter((t) => t.path !== path);
        setActiveTabPath(remaining.length > 0 ? remaining[remaining.length - 1].path : null);
      }
      await loadFileTree();
    } catch (err) {
      console.error('Failed to delete file:', err);
    }
  }, [workspaceId, loadFileTree, openTabs, activeTabPath]);

  // Rename file
  const handleRenameFile = useCallback(async (oldPath: string, newPath: string) => {
    try {
      await fetchApi(`/api/v1/workspaces/${workspaceId}/code/rename`, {
        method: 'POST',
        body: JSON.stringify({ oldPath, newPath }),
      });
      // Update tab if open
      setOpenTabs((prev) =>
        prev.map((t) =>
          t.path === oldPath
            ? { ...t, path: newPath, label: newPath.split('/').pop() ?? newPath }
            : t
        )
      );
      if (activeTabPath === oldPath) setActiveTabPath(newPath);
      await loadFileTree();
    } catch (err) {
      console.error('Failed to rename file:', err);
    }
  }, [workspaceId, loadFileTree, activeTabPath]);

  // AI suggestion
  const handleAiSuggest = useCallback(async () => {
    if (!activeTab || !aiPrompt.trim()) return;
    try {
      setAiLoading(true);
      setAiDiff(null);
      const data = await fetchApi<{ diff: DiffResult }>(
        `/api/v1/workspaces/${workspaceId}/code/suggest`,
        {
          method: 'POST',
          body: JSON.stringify({
            path: activeTab.path,
            content: activeTab.content,
            prompt: aiPrompt.trim(),
          }),
        }
      );
      setAiDiff(data.diff);
    } catch (err) {
      console.error('AI suggestion failed:', err);
    } finally {
      setAiLoading(false);
    }
  }, [activeTab, aiPrompt, workspaceId]);

  // Accept AI suggestion: apply the modified content to the active tab and recompute dirty
  // state via the pure `applyAiDiffDecision` transition (Requirement 5.2).
  const handleAcceptAiDiff = useCallback(() => {
    if (!aiDiff || !activeTabPath) return;
    setOpenTabs((prev) =>
      prev.map((t) => {
        if (t.path !== activeTabPath) return t;
        const next = applyAiDiffDecision(
          { content: t.content, savedContent: t.originalContent, isDirty: t.isDirty },
          'accept',
          aiDiff.modified
        );
        return { ...t, content: next.content, isDirty: next.isDirty };
      })
    );
    setAiDiff(null);
    setAiPrompt('');
  }, [aiDiff, activeTabPath]);

  // Reject AI suggestion: discard it and leave the active tab content unchanged (Requirement 5.3).
  const handleRejectAiDiff = useCallback(() => {
    setAiDiff(null);
  }, []);

  // Sidebar resize: `allotment` drives divider dragging (Requirements 9.1, 9.2). On drag end the
  // resulting size array is persisted for the user via the SettingsProvider (Requirement 9.3).
  // `sizes[0]` is the sidebar pane width in px.
  const handleSidebarDragEnd = useCallback(
    (sizes: number[]) => {
      const sidebar = sizes[0];
      if (typeof sidebar !== 'number' || !Number.isFinite(sidebar)) return;
      updateLayout({ ...layout, [SIDEBAR_LAYOUT_KEY]: Math.round(sidebar) });
    },
    [layout, updateLayout]
  );

  // Bottom-panel resize (vertical split beneath the editor). `sizes[1]` is the bottom region
  // height; persisted only while the region is visible, mirroring the sidebar pattern (Req 9.4).
  const handleBottomDragEnd = useCallback(
    (sizes: number[]) => {
      if (!bottomPanelRef.current) return;
      const bottom = sizes[1];
      if (typeof bottom !== 'number' || !Number.isFinite(bottom)) return;
      updateLayout({ ...layout, [BOTTOM_PANEL_LAYOUT_KEY]: Math.round(bottom) });
    },
    [layout, updateLayout]
  );

  // Quick open: fuzzy-rank the flattened file list by descending match score via `fzf`
  // (Requirements 7.1, 7.2). An empty query yields the default file list (Requirement 7.5).
  const allFiles = flattenTree(fileTree);
  const quickOpenResults = rankFuzzy(allFiles, quickOpenQuery, (f) => f.path)
    .slice(0, 20)
    .map((r) => r.item);

  // Modified files set
  const modifiedFiles = new Set(openTabs.filter((t) => t.isDirty).map((t) => t.path));

  // Monaco language id for the AI diff editor (mirror MonacoEditor's terraform → hcl mapping).
  const activeLang = activeTab?.language ?? 'plaintext';
  const aiDiffLanguage = activeLang === 'terraform' || activeLang === 'hcl' ? 'hcl' : activeLang;

  // Command Palette registry (task 20.2, Requirement 8.6). Each action is wired to the matching
  // orchestrated surface: save → existing save handler, format → Monaco format-document action,
  // toggleTerminal/toggleProblemsPanel → the bottom panel region, openSettings → the settings
  // dialog. Refs/state setters and the stable `toggleBottomPanel` keep the registry identity fixed.
  const commandPaletteCommands = useMemo(
    () =>
      buildCommandRegistry({
        saveActiveFile: () => handleSaveRef.current(),
        formatDocument: () => {
          editorInstanceRef.current?.getAction('editor.action.formatDocument')?.run();
        },
        toggleTerminal: () => toggleBottomPanel('terminal'),
        toggleProblemsPanel: () => toggleBottomPanel('problems'),
        openSettings: () => setSettingsOpen(true),
      }),
    [toggleBottomPanel]
  );

  return (
    <div className={styles.ide}>
      {/* Body: activity bar + resizable sidebar/editor split (Requirements 9.1, 9.2) */}
      <div className={styles.ideBody}>
        {/* Activity Bar */}
        <div className={styles.activityBar}>
          <button
            className={`${styles.activityButton} ${sidebarPanel === 'files' ? styles.activityButtonActive : ''}`}
            onClick={() => setSidebarPanel('files')}
            title="Explorer"
          >
            📁
          </button>
          <button
            className={`${styles.activityButton} ${sidebarPanel === 'search' ? styles.activityButtonActive : ''}`}
            onClick={() => setSidebarPanel('search')}
            title="Search"
          >
            🔍
          </button>
          <button
            className={`${styles.activityButton} ${sidebarPanel === 'ai' ? styles.activityButtonActive : ''}`}
            onClick={() => setSidebarPanel('ai')}
            title="AI Assistant"
          >
            🤖
          </button>

          <div className={styles.activitySpacer} />

          {/* Bottom-panel toggles (Requirements 2.3, 3.1, 8.6) */}
          <button
            className={`${styles.activityButton} ${bottomPanel === 'problems' ? styles.activityButtonActive : ''}`}
            onClick={() => toggleBottomPanel('problems')}
            title="Problems"
          >
            ⚠️
          </button>
          <button
            className={`${styles.activityButton} ${bottomPanel === 'terminal' ? styles.activityButtonActive : ''}`}
            onClick={() => toggleBottomPanel('terminal')}
            title="Terminal"
          >
            💻
          </button>
          <button
            className={styles.activityButton}
            onClick={() => setSettingsOpen(true)}
            title="Editor Settings"
          >
            ⚙️
          </button>
        </div>

        {/* Resizable split: sidebar + editor area, managed by allotment (Requirements 9.1, 9.2) */}
        <div className={styles.splitRoot}>
          <Allotment onDragEnd={handleSidebarDragEnd}>
            <Allotment.Pane
              minSize={MIN_SIDEBAR_WIDTH}
              maxSize={MAX_SIDEBAR_WIDTH}
              preferredSize={restoredSidebarWidth.current}
            >
              {/* Sidebar */}
              <div className={styles.sidebar}>
                {sidebarPanel === 'files' && (
                  <>
                    <div className={styles.sidebarHeader}>{workspaceName || 'Explorer'}</div>
                    <div className={styles.sidebarContent}>
                      {treeLoading ? (
                        <div style={{ padding: '12px', color: '#888' }}>Loading...</div>
                      ) : fileTree.length === 0 ? (
                        <div style={{ padding: '12px', color: '#888' }}>No files yet. Right-click to create.</div>
                      ) : (
                        <FileTree
                          nodes={fileTree}
                          activeFile={activeTabPath}
                          onSelectFile={handleOpenFile}
                          onCreateFile={handleCreateFile}
                          onCreateFolder={handleCreateFolder}
                          onDeleteFile={handleDeleteFile}
                          onRenameFile={handleRenameFile}
                          modifiedFiles={modifiedFiles}
                        />
                      )}
                    </div>
                  </>
                )}

                {sidebarPanel === 'search' && (
                  <>
                    <div className={styles.sidebarHeader}>Search</div>
                    {/* Ripgrep-backed content search (Requirements 6.2, 6.4) — replaces the prior
                        filename-only `.includes()` filter. Selecting a match opens the file and
                        moves the cursor to the matched line via the shared `openFileAt`. */}
                    <div className={styles.sidebarContent}>
                      <ContentSearchPanel
                        workspaceId={workspaceId}
                        onOpenFile={(path, line) => openFileAt(path, line)}
                      />
                    </div>
                  </>
                )}

                {sidebarPanel === 'ai' && (
                  <>
                    <div className={styles.sidebarHeader}>AI Assistant</div>
                    <div className={styles.aiPanel}>
                      <div className={styles.aiPromptArea}>
                        <textarea
                          className={styles.aiPromptInput}
                          placeholder={
                            activeTab
                              ? 'Describe changes you want to make...'
                              : 'Open a file first to use AI suggestions'
                          }
                          value={aiPrompt}
                          onChange={(e) => setAiPrompt(e.target.value)}
                          disabled={!activeTab}
                          onKeyDown={(e) => {
                            if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
                              handleAiSuggest();
                            }
                          }}
                        />
                        <button
                          className={styles.aiSendButton}
                          onClick={handleAiSuggest}
                          disabled={!activeTab || !aiPrompt.trim() || aiLoading}
                        >
                          {aiLoading ? 'Thinking...' : 'Suggest (Ctrl+Enter)'}
                        </button>
                      </div>
                      {aiDiff && (
                        <div className={styles.aiResult}>
                          <div className={styles.aiDescription}>{aiDiff.description}</div>
                          <div className={styles.aiDiffEditor}>
                            <DiffEditor
                              height="100%"
                              width="100%"
                              theme="terraform-dark"
                              language={aiDiffLanguage}
                              original={activeTab?.content ?? aiDiff.original}
                              modified={aiDiff.modified}
                              options={{
                                readOnly: true,
                                renderSideBySide: false,
                                minimap: { enabled: false },
                                scrollBeyondLastLine: false,
                                lineNumbers: 'off',
                                fontSize: 12,
                                automaticLayout: true,
                                renderOverviewRuler: false,
                                folding: false,
                              }}
                            />
                          </div>
                          <div className={styles.aiActions}>
                            <button className={styles.aiAcceptBtn} onClick={handleAcceptAiDiff}>
                              ✓ Accept
                            </button>
                            <button className={styles.aiRejectBtn} onClick={handleRejectAiDiff}>
                              ✗ Reject
                            </button>
                          </div>
                        </div>
                      )}
                    </div>
                  </>
                )}
              </div>
            </Allotment.Pane>

            {/* Editor column: editor area over an optional bottom panel (Terminal / Problems),
                split vertically by allotment. The bottom pane's height persists via `updateLayout`
                (Requirement 9.4). */}
            <Allotment.Pane>
              <Allotment vertical onDragEnd={handleBottomDragEnd}>
                <Allotment.Pane>
                  <div className={styles.editorArea}>
                    <EditorTabs
                      tabs={openTabs.map((t) => ({ path: t.path, label: t.label, isDirty: t.isDirty }))}
                      activeTab={activeTabPath}
                      onSelectTab={setActiveTabPath}
                      onCloseTab={handleCloseTab}
                    />
                    <div className={styles.editorContent}>
                      {activeTab ? (
                        <MonacoEditor
                          value={activeTab.content}
                          language={activeTab.language}
                          onChange={handleEditorChange}
                          onSave={handleSave}
                          onCursorChange={handleCursorChange}
                          onEditorMount={handleEditorMount}
                          workspaceId={workspaceId}
                          onLspStatus={setLspStatus}
                          revealPosition={revealPosition}
                        />
                      ) : (
                        <div className={styles.welcomePane}>
                          <h2>{workspaceName || 'Code Editor'}</h2>
                          <p>Open a file from the explorer to start editing</p>
                          <p>
                            <kbd>Ctrl+P</kbd> Quick Open &nbsp; <kbd>Ctrl+S</kbd> Save &nbsp; <kbd>Ctrl+W</kbd> Close Tab
                          </p>
                        </div>
                      )}

                      {/* Quick Open Overlay */}
                      {quickOpenVisible && (
                        <div className={styles.quickOpen}>
                          <input
                            ref={quickOpenInputRef}
                            className={styles.quickOpenInput}
                            placeholder="Search files by name..."
                            value={quickOpenQuery}
                            onChange={(e) => setQuickOpenQuery(e.target.value)}
                            onKeyDown={(e) => {
                              if (e.key === 'Escape') setQuickOpenVisible(false);
                              if (e.key === 'Enter' && quickOpenResults.length > 0) {
                                handleOpenFile(quickOpenResults[0].path);
                                setQuickOpenVisible(false);
                              }
                            }}
                          />
                          <div className={styles.quickOpenResults}>
                            {quickOpenResults.map((f) => (
                              <div
                                key={f.path}
                                className={styles.quickOpenItem}
                                onClick={() => {
                                  handleOpenFile(f.path);
                                  setQuickOpenVisible(false);
                                }}
                              >
                                <span>{f.name}</span>
                                <span className={styles.quickOpenItemPath}>{f.path}</span>
                              </div>
                            ))}
                          </div>
                        </div>
                      )}
                    </div>
                  </div>
                </Allotment.Pane>

                {/* Bottom panel region (Requirements 2.3, 3.1, 9.4). Kept out of the tree entirely
                    when collapsed so the Terminal WebSocket only connects while visible. */}
                <Allotment.Pane
                  visible={bottomPanel !== null}
                  minSize={MIN_BOTTOM_PANEL_HEIGHT}
                  preferredSize={restoredBottomHeight.current}
                >
                  <div className={styles.bottomPanel}>
                    <div className={styles.bottomPanelHeader}>
                      <button
                        className={`${styles.bottomPanelTab} ${bottomPanel === 'problems' ? styles.bottomPanelTabActive : ''}`}
                        onClick={() => setBottomPanel('problems')}
                      >
                        Problems
                      </button>
                      <button
                        className={`${styles.bottomPanelTab} ${bottomPanel === 'terminal' ? styles.bottomPanelTabActive : ''}`}
                        onClick={() => setBottomPanel('terminal')}
                      >
                        Terminal
                      </button>
                      <div className={styles.activitySpacer} />
                      <button
                        className={styles.bottomPanelClose}
                        onClick={() => setBottomPanel(null)}
                        title="Close panel"
                        aria-label="Close panel"
                      >
                        ✕
                      </button>
                    </div>
                    <div className={styles.bottomPanelContent}>
                      {bottomPanel === 'problems' && (
                        // LSP diagnostics come from the DiagnosticsStore; `terraform validate`
                        // results are supplied here and unioned by `mergeDiagnostics` (Req 19.3).
                        <ProblemsPanel onOpenFile={openFileAt} extraDiagnostics={validateDiagnostics} />
                      )}
                      {bottomPanel === 'terminal' && (
                        <Terminal workspaceId={workspaceId} />
                      )}
                    </div>
                  </div>
                </Allotment.Pane>
              </Allotment>
            </Allotment.Pane>
          </Allotment>
        </div>
      </div>

      {/* Command Palette (Ctrl+Shift+P) — distinct from Quick Open (Ctrl+P) */}
      <CommandPalette
        open={commandPaletteVisible}
        onOpenChange={setCommandPaletteVisible}
        commands={commandPaletteCommands}
      />

      {/* Editor Settings dialog (Requirements 8.6, 11.1, 11.2) */}
      <Modal open={settingsOpen} onClose={() => setSettingsOpen(false)} title="Editor Settings">
        <div className={styles.settingsForm}>
          <label className={styles.settingsField}>
            <span className={styles.settingsLabel}>Theme</span>
            <select
              className={styles.settingsControl}
              value={settings.theme}
              onChange={(e) => updateSettings({ theme: e.target.value })}
            >
              {THEME_OPTIONS.map((opt) => (
                <option key={opt.value} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </select>
          </label>

          <label className={styles.settingsField}>
            <span className={styles.settingsLabel}>Font Size</span>
            <input
              className={styles.settingsControl}
              type="number"
              min={8}
              max={40}
              value={settings.fontSize}
              onChange={(e) => {
                const next = Number(e.target.value);
                if (Number.isFinite(next)) updateSettings({ fontSize: next });
              }}
            />
          </label>

          <label className={styles.settingsField}>
            <span className={styles.settingsLabel}>Tab Size</span>
            <input
              className={styles.settingsControl}
              type="number"
              min={1}
              max={8}
              value={settings.tabSize}
              onChange={(e) => {
                const next = Number(e.target.value);
                if (Number.isFinite(next)) updateSettings({ tabSize: next });
              }}
            />
          </label>

          <label className={styles.settingsField}>
            <span className={styles.settingsLabel}>Keymap</span>
            <select
              className={styles.settingsControl}
              value={settings.keymap}
              onChange={(e) => updateSettings({ keymap: e.target.value })}
            >
              {EDITOR_KEYMAPS.map((km) => (
                <option key={km} value={km}>
                  {km.charAt(0).toUpperCase() + km.slice(1)}
                </option>
              ))}
            </select>
          </label>
        </div>
      </Modal>

      {/* Status Bar */}
      <div className={styles.statusBar}>
        <StatusBar
          filePath={activeTab?.path ?? null}
          line={cursorLine}
          col={cursorCol}
          language={activeTab?.language ?? ''}
          isDirty={activeTab?.isDirty ?? false}
          saving={saving}
          lspStatus={lspStatus}
        />
      </div>
    </div>
  );
};

/**
 * IDE root. Wraps the editor tree in {@link SettingsProvider} so `useEditorSettings` resolves real
 * per-user values (theme/font/tab/keymap + persisted layout). The app already mounts a
 * `QueryClientProvider` at the root (`main.tsx`), which the react-query-backed SettingsProvider
 * requires.
 */
const IDE: React.FC<IDEProps> = (props) => (
  <SettingsProvider>
    <IDEContent {...props} />
  </SettingsProvider>
);

export default IDE;
