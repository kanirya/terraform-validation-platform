/**
 * Pure editor-settings → Monaco-options mapping and documented defaults (task 21.2).
 *
 * The `SettingsProvider` loads the user's `EditorSettings` from `GET /api/v1/editor-settings`
 * and applies them to the Monaco editor. The *mapping* from settings to Monaco editor options is
 * factored out here as a pure function — free of React, Monaco runtime, and any I/O — so it can be
 * unit- and property-tested in isolation (task 21.3 / Property 16: settings → Monaco options).
 *
 * Documented defaults (Requirement 11.5): when no settings are persisted for the user, the IDE
 * falls back to theme "terraform-dark", fontSize 14, tabSize 2, keymap "default". These mirror the
 * backend `EditorPreferences` defaults so client and server agree on the default branch.
 */

import type { EditorSettings } from '../../../api/editor';

/** Supported keymaps (mirrors backend `Keymap`: default | vim | emacs). */
export const EDITOR_KEYMAPS = ['default', 'vim', 'emacs'] as const;
export type EditorKeymap = (typeof EDITOR_KEYMAPS)[number];

/**
 * Documented default editor settings (Requirement 11.5). The empty `layout` map means "apply
 * default panel sizes" (Requirement 9.5) — the Layout_Manager supplies its own fallbacks.
 */
export const DEFAULT_EDITOR_SETTINGS: EditorSettings = {
  theme: 'terraform-dark',
  fontSize: 14,
  tabSize: 2,
  keymap: 'default',
  layout: {},
};

/** Coerce an arbitrary keymap string to a supported {@link EditorKeymap}, defaulting to "default". */
export function normalizeKeymap(keymap: string | null | undefined): EditorKeymap {
  return (EDITOR_KEYMAPS as readonly string[]).includes(keymap ?? '')
    ? (keymap as EditorKeymap)
    : 'default';
}

/**
 * Fill any missing/invalid fields of a partial settings payload with the documented defaults,
 * returning a complete {@link EditorSettings}. Used both to hydrate the optimistic localStorage
 * cache and to normalize server responses before applying them.
 */
export function mergeEditorSettings(partial?: Partial<EditorSettings> | null): EditorSettings {
  const p = partial ?? {};
  return {
    theme: typeof p.theme === 'string' && p.theme.length > 0 ? p.theme : DEFAULT_EDITOR_SETTINGS.theme,
    fontSize:
      typeof p.fontSize === 'number' && Number.isFinite(p.fontSize)
        ? p.fontSize
        : DEFAULT_EDITOR_SETTINGS.fontSize,
    tabSize:
      typeof p.tabSize === 'number' && Number.isFinite(p.tabSize)
        ? p.tabSize
        : DEFAULT_EDITOR_SETTINGS.tabSize,
    keymap: normalizeKeymap(p.keymap),
    layout: p.layout && typeof p.layout === 'object' ? { ...p.layout } : { ...DEFAULT_EDITOR_SETTINGS.layout },
  };
}

/**
 * The Monaco editor options derived from an {@link EditorSettings} value. Field names match the
 * corresponding Monaco option names so the object can be spread onto the editor's `options`
 * (`fontSize`, `tabSize`) and `theme` props. `keymap` is carried through for the keybinding layer.
 */
export interface EditorSettingsMonacoOptions {
  /** Monaco theme id applied via the editor's `theme` prop / `monaco.editor.setTheme`. */
  theme: string;
  /** Editor font size in px (Monaco `fontSize` option). */
  fontSize: number;
  /** Indentation width in spaces (Monaco model `tabSize`). */
  tabSize: number;
  /** Active keymap; drives which keybinding set the editor installs. */
  keymap: EditorKeymap;
}

/**
 * Map an {@link EditorSettings} value to the corresponding Monaco editor options (Property 16).
 * This is a pure, total function: every field of the result is derived directly from the settings
 * so that applying the result updates the matching Monaco option to match the setting.
 */
export function editorSettingsToMonacoOptions(settings: EditorSettings): EditorSettingsMonacoOptions {
  return {
    theme: settings.theme,
    fontSize: settings.fontSize,
    tabSize: settings.tabSize,
    keymap: normalizeKeymap(settings.keymap),
  };
}
