// Pure theme-resolution helpers shared by the ThemeProvider.
//
// Requirements:
//   19.1 Provide light and dark themes; applying a selection themes all surfaces.
//   19.2 Where the user has not chosen a theme, apply the OS-preferred theme.
//
// These functions are deliberately free of React/DOM so they can be unit-tested in the
// default (node) test environment.

/** A user's stored theme preference. `system` defers to the operating system. */
export type ThemePreference = 'light' | 'dark' | 'system';

/** The concrete theme actually applied to the DOM. */
export type ResolvedTheme = 'light' | 'dark';

export const THEME_STORAGE_KEY = 'vis:theme';

/**
 * Resolve a stored preference into the concrete theme to apply.
 * When the preference is `system`, the OS preference (does it prefer dark?) decides.
 */
export function resolveTheme(preference: ThemePreference, systemPrefersDark: boolean): ResolvedTheme {
  if (preference === 'system') {
    return systemPrefersDark ? 'dark' : 'light';
  }
  return preference;
}

/** Normalize an arbitrary persisted value into a valid preference, defaulting to `system` (19.2). */
export function normalizePreference(value: string | null | undefined): ThemePreference {
  return value === 'light' || value === 'dark' || value === 'system' ? value : 'system';
}
