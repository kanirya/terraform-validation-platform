import React, { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from 'react';
import { translate, type MessageCatalog, type TranslateParams } from './translate';
import { en } from './messages/en';

// Registry of available locales. New languages are added here without touching components,
// satisfying "translated without code changes" (Requirement 25.7).
const CATALOGS: Record<string, MessageCatalog> = {
  en,
};

const DEFAULT_LOCALE = 'en';
const LOCALE_STORAGE_KEY = 'vis:locale';

export type TranslateFn = (key: string, params?: TranslateParams) => string;

interface I18nContextValue {
  locale: string;
  availableLocales: string[];
  setLocale: (locale: string) => void;
  t: TranslateFn;
}

const I18nContext = createContext<I18nContextValue | null>(null);

/** Pick a supported locale: explicit override → stored → browser language → default. */
export function detectLocale(override?: string): string {
  const candidates = [
    override,
    typeof localStorage !== 'undefined' ? localStorage.getItem(LOCALE_STORAGE_KEY) ?? undefined : undefined,
    typeof navigator !== 'undefined' ? navigator.language?.split('-')[0] : undefined,
  ];
  for (const candidate of candidates) {
    if (candidate && CATALOGS[candidate]) return candidate;
  }
  return DEFAULT_LOCALE;
}

export function I18nProvider({ children, locale: localeProp }: { children: ReactNode; locale?: string }) {
  const [locale, setLocaleState] = useState<string>(() => detectLocale(localeProp));

  const setLocale = useCallback((next: string) => {
    if (!CATALOGS[next]) return;
    setLocaleState(next);
    try {
      localStorage.setItem(LOCALE_STORAGE_KEY, next);
    } catch {
      /* storage unavailable — keep in-memory locale */
    }
  }, []);

  const value = useMemo<I18nContextValue>(() => {
    const catalog = CATALOGS[locale] ?? en;
    return {
      locale,
      availableLocales: Object.keys(CATALOGS),
      setLocale,
      t: (key, params) => translate(catalog, key, params),
    };
  }, [locale, setLocale]);

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

/** Access the translation function and locale controls. Falls back to English outside a provider. */
export function useTranslation(): I18nContextValue {
  const ctx = useContext(I18nContext);
  if (ctx) return ctx;
  return {
    locale: DEFAULT_LOCALE,
    availableLocales: Object.keys(CATALOGS),
    setLocale: () => {},
    t: (key, params) => translate(en, key, params),
  };
}
