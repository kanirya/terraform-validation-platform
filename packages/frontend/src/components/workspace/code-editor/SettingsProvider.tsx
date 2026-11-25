/**
 * Editor settings context + react-query provider (task 21.2).
 *
 * `SettingsProvider` loads the authenticated user's editor settings from
 * `GET /api/v1/editor-settings` on mount, exposes them (plus the derived Monaco options and the
 * persisted layout size map) through React context, and persists changes back via
 * `PUT /api/v1/editor-settings`. Consumers apply the settings to Monaco (`MonacoEditor.tsx`) and
 * restore/persist layout sizes (`IDE.tsx`).
 *
 * Behavior:
 *   - On mount, fetch settings; while loading (and on failure) fall back to the documented defaults
 *     (Requirements 11.4, 11.5, 9.4, 9.5). The backend itself returns defaults when nothing is
 *     persisted, so the default branch is exercised transparently.
 *   - `updateSettings`/`updateLayout` optimistically update the cache and issue the PUT so the
 *     active editor reflects the change immediately (Requirements 11.2, 11.3, 9.3).
 *   - A short-lived `localStorage` cache hydrates the context before the server value arrives, so a
 *     returning user doesn't flash default settings (per the design's optimistic-hydration note).
 *
 * The settings→Monaco-options mapping lives in the pure `editorSettings.ts` module so it can be
 * property-tested (task 21.3 / Property 16); this file only wires I/O and React state around it.
 */

import React, { createContext, useCallback, useContext, useEffect, useMemo } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  getEditorSettings,
  updateEditorSettings,
  type EditorSettings,
} from '../../../api/editor';
import {
  DEFAULT_EDITOR_SETTINGS,
  editorSettingsToMonacoOptions,
  mergeEditorSettings,
  type EditorSettingsMonacoOptions,
} from './editorSettings';

/** react-query cache key for the current user's editor settings. */
export const EDITOR_SETTINGS_QUERY_KEY = ['editor-settings'] as const;

/** localStorage key for the optimistic-hydration cache. */
const LOCAL_CACHE_KEY = 'tfvp.editor-settings';

/** Value exposed by {@link EditorSettingsContext}. */
export interface EditorSettingsContextValue {
  /** The effective, fully-populated editor settings (never partial). */
  settings: EditorSettings;
  /** Monaco options derived from {@link settings} (theme, fontSize, tabSize, keymap). */
  monacoOptions: EditorSettingsMonacoOptions;
  /** Persisted panel size map, keyed by region id (Requirement 9.4). */
  layout: Record<string, number>;
  /** True while the initial settings fetch is in flight. */
  isLoading: boolean;
  /** Merge a partial settings change, apply it optimistically, and persist it (Req 11.2, 11.3). */
  updateSettings: (patch: Partial<EditorSettings>) => void;
  /** Persist an updated panel size map for the current user (Requirement 9.3). */
  updateLayout: (layout: Record<string, number>) => void;
}

const defaultMonacoOptions = editorSettingsToMonacoOptions(DEFAULT_EDITOR_SETTINGS);

/**
 * Default context value used when no {@link SettingsProvider} is mounted (e.g. `MonacoEditor` in
 * isolation or in tests). Mutators are no-ops and settings resolve to the documented defaults, so
 * consumers behave identically to the pre-settings hardcoded configuration.
 */
const defaultContextValue: EditorSettingsContextValue = {
  settings: DEFAULT_EDITOR_SETTINGS,
  monacoOptions: defaultMonacoOptions,
  layout: DEFAULT_EDITOR_SETTINGS.layout,
  isLoading: false,
  updateSettings: () => {},
  updateLayout: () => {},
};

const EditorSettingsContext = createContext<EditorSettingsContextValue>(defaultContextValue);

/** Read the optimistic-hydration cache, if present and parseable. */
function readCache(): EditorSettings | undefined {
  try {
    const raw = localStorage.getItem(LOCAL_CACHE_KEY);
    return raw ? mergeEditorSettings(JSON.parse(raw) as Partial<EditorSettings>) : undefined;
  } catch {
    return undefined;
  }
}

/** Write the optimistic-hydration cache; failures (quota/private mode) are ignored. */
function writeCache(settings: EditorSettings): void {
  try {
    localStorage.setItem(LOCAL_CACHE_KEY, JSON.stringify(settings));
  } catch {
    /* ignore */
  }
}

export interface SettingsProviderProps {
  children: React.ReactNode;
}

/** Provides editor settings + layout to descendants, backed by react-query and the settings API. */
export const SettingsProvider: React.FC<SettingsProviderProps> = ({ children }) => {
  const queryClient = useQueryClient();

  const query = useQuery<EditorSettings>({
    queryKey: EDITOR_SETTINGS_QUERY_KEY,
    queryFn: getEditorSettings,
    // Hydrate synchronously from the local cache so we don't flash defaults for returning users.
    placeholderData: readCache,
    staleTime: 5 * 60_000,
  });

  // Keep the optimistic-hydration cache in sync with the freshest server value.
  useEffect(() => {
    if (query.data) writeCache(mergeEditorSettings(query.data));
  }, [query.data]);

  const mutation = useMutation({
    mutationFn: (next: EditorSettings) => updateEditorSettings(next),
    onSuccess: (saved) => {
      const merged = mergeEditorSettings(saved);
      queryClient.setQueryData(EDITOR_SETTINGS_QUERY_KEY, merged);
      writeCache(merged);
    },
  });

  // Effective settings: freshest server/cache value, normalized against documented defaults.
  const settings = useMemo(() => mergeEditorSettings(query.data), [query.data]);

  const persist = useCallback(
    (next: EditorSettings) => {
      // Optimistically reflect the change everywhere immediately (Requirements 11.2, 9.3)...
      queryClient.setQueryData(EDITOR_SETTINGS_QUERY_KEY, next);
      writeCache(next);
      // ...then persist for the user (Requirements 11.3, 9.3).
      mutation.mutate(next);
    },
    [queryClient, mutation]
  );

  const updateSettings = useCallback(
    (patch: Partial<EditorSettings>) => {
      persist(mergeEditorSettings({ ...settings, ...patch }));
    },
    [persist, settings]
  );

  const updateLayout = useCallback(
    (layout: Record<string, number>) => {
      persist(mergeEditorSettings({ ...settings, layout }));
    },
    [persist, settings]
  );

  const value = useMemo<EditorSettingsContextValue>(
    () => ({
      settings,
      monacoOptions: editorSettingsToMonacoOptions(settings),
      layout: settings.layout,
      isLoading: query.isLoading,
      updateSettings,
      updateLayout,
    }),
    [settings, query.isLoading, updateSettings, updateLayout]
  );

  return <EditorSettingsContext.Provider value={value}>{children}</EditorSettingsContext.Provider>;
};

/**
 * Access the editor settings context. Safe to call without a {@link SettingsProvider}: it returns
 * the documented defaults with no-op mutators, so `MonacoEditor` works standalone and in tests.
 */
export function useEditorSettings(): EditorSettingsContextValue {
  return useContext(EditorSettingsContext);
}
