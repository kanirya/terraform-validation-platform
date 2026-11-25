export { default as IDE } from './IDE';
export { default as MonacoEditor } from './MonacoEditor';
export { default as FileTree } from './FileTree';
export { default as EditorTabs } from './EditorTabs';
export { default as Terminal } from './Terminal';
export { default as CommandPalette, type CommandPaletteProps } from './CommandPalette';
export {
  buildCommandRegistry,
  rankCommands,
  resolvePaletteEvent,
  executePaletteEvent,
  type Command,
  type CommandPaletteActions,
  type PaletteEvent,
  type PaletteOutcome,
} from './commandPaletteCore';
export {
  default as ProblemsPanel,
  mergeDiagnostics,
  formatSeveritySummary,
  type ProblemsPanelProps,
} from './ProblemsPanel';
export {
  DiagnosticsStore,
  DiagnosticsProvider,
  diagnosticsStore,
  useDiagnostics,
  useDiagnosticsStore,
  useDiagnosticCounts,
  countDiagnosticsBySeverity,
  type Diagnostic,
  type DiagnosticSeverity,
  type DiagnosticCounts,
} from './DiagnosticsStore';
export {
  SettingsProvider,
  useEditorSettings,
  EDITOR_SETTINGS_QUERY_KEY,
  type EditorSettingsContextValue,
  type SettingsProviderProps,
} from './SettingsProvider';
export {
  DEFAULT_EDITOR_SETTINGS,
  EDITOR_KEYMAPS,
  editorSettingsToMonacoOptions,
  mergeEditorSettings,
  normalizeKeymap,
  type EditorKeymap,
  type EditorSettingsMonacoOptions,
} from './editorSettings';
