import React, { createContext, useContext, useState, useEffect, useCallback, useMemo, type ReactNode } from 'react';
import {
  resolveTheme,
  normalizePreference,
  THEME_STORAGE_KEY,
  type ThemePreference,
  type ResolvedTheme,
} from './themeResolve';

// Theme provider implementing token-based light/dark theming with an OS-preference default.
//
// Requirements:
//   19.1 Provide light and dark themes; selecting one themes all surfaces.
//   19.2 With no explicit choice, apply the OS-preferred theme.
//   19.3 Surfaces are styled with Design Tokens (see styles/tokens.css) so a single
//        `data-theme` attribute on <html> flips every component consistently.
//
// The concrete theme is applied by setting `data-theme` on the document element; the token
// stylesheet defines the palette for each theme, so no per-variable JS is needed.

const DARK_MEDIA_QUERY = '(prefers-color-scheme: dark)';

interface ThemeContextValue {
  /** The user's stored preference (`system` follows the OS). */
  theme: ThemePreference;
  /** The concrete theme currently applied. */
  resolvedTheme: ResolvedTheme;
  /** Set the preference explicitly. */
  setTheme: (theme: ThemePreference) => void;
  /** True when the applied theme is dark (kept for backwards compatibility). */
  dark: boolean;
  /** Toggle between explicit light and dark (kept for backwards compatibility). */
  toggle: () => void;
}

const ThemeContext = createContext<ThemeContextValue | null>(null);

function prefersDark(): boolean {
  return typeof window !== 'undefined' && typeof window.matchMedia === 'function'
    ? window.matchMedia(DARK_MEDIA_QUERY).matches
    : true; // default to dark when matchMedia is unavailable (matches the app's default palette)
}

function readStoredPreference(): ThemePreference {
  try {
    return normalizePreference(localStorage.getItem(THEME_STORAGE_KEY));
  } catch {
    return 'system';
  }
}

export function ThemeProvider({ children }: { children: ReactNode }) {
  const [theme, setThemeState] = useState<ThemePreference>(() => readStoredPreference());
  const [systemDark, setSystemDark] = useState<boolean>(() => prefersDark());

  // Track OS preference changes so `system` stays live (19.2).
  useEffect(() => {
    if (typeof window === 'undefined' || typeof window.matchMedia !== 'function') return;
    const mql = window.matchMedia(DARK_MEDIA_QUERY);
    const listener = (e: MediaQueryListEvent) => setSystemDark(e.matches);
    mql.addEventListener('change', listener);
    return () => mql.removeEventListener('change', listener);
  }, []);

  const resolvedTheme = useMemo(() => resolveTheme(theme, systemDark), [theme, systemDark]);

  // Apply the resolved theme to the DOM and persist the preference (19.1, 19.3).
  useEffect(() => {
    const root = document.documentElement;
    root.setAttribute('data-theme', resolvedTheme);
    root.style.colorScheme = resolvedTheme;
    try {
      localStorage.setItem(THEME_STORAGE_KEY, theme);
    } catch {
      /* storage unavailable — keep in-memory preference */
    }
  }, [resolvedTheme, theme]);

  const setTheme = useCallback((next: ThemePreference) => setThemeState(next), []);
  const toggle = useCallback(
    () => setThemeState(resolveTheme(theme, systemDark) === 'dark' ? 'light' : 'dark'),
    [theme, systemDark],
  );

  const value = useMemo<ThemeContextValue>(
    () => ({ theme, resolvedTheme, setTheme, dark: resolvedTheme === 'dark', toggle }),
    [theme, resolvedTheme, setTheme, toggle],
  );

  return <ThemeContext.Provider value={value}>{children}</ThemeContext.Provider>;
}

export function useTheme(): ThemeContextValue {
  const ctx = useContext(ThemeContext);
  if (ctx) return ctx;
  // Safe fallback outside a provider.
  return {
    theme: 'system',
    resolvedTheme: 'dark',
    setTheme: () => {},
    dark: true,
    toggle: () => {},
  };
}
