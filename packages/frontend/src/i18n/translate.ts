// Pure translation primitives for the message-catalog based i18n mechanism.
//
// Requirement 25.7: Externalize all user-facing text through a localization mechanism so the
// interface can be translated without code changes.
//
// A catalog is a flat map of dot-delimited keys to message templates. Templates may contain
// `{name}` placeholders that are substituted from the supplied params. Keeping this logic pure
// (no React) makes it trivially unit-testable and reusable outside components.

export type MessageCatalog = Record<string, string>;

export type TranslateParams = Record<string, string | number>;

/** Matches `{token}` placeholders where token is a simple identifier. */
const PLACEHOLDER = /\{(\w+)\}/g;

/**
 * Interpolate `{name}` placeholders in a template using the given params.
 * Unknown placeholders are left intact so missing data is visible rather than silently dropped.
 */
export function interpolate(template: string, params?: TranslateParams): string {
  if (!params) return template;
  return template.replace(PLACEHOLDER, (match, token: string) => {
    const value = params[token];
    return value === undefined || value === null ? match : String(value);
  });
}

/**
 * Look up `key` in `catalog` and interpolate params.
 * When the key is absent the key itself is returned, which keeps the UI functional and makes
 * untranslated strings obvious during development.
 */
export function translate(catalog: MessageCatalog, key: string, params?: TranslateParams): string {
  const template = Object.prototype.hasOwnProperty.call(catalog, key) ? catalog[key] : undefined;
  if (template === undefined) {
    return interpolate(key, params);
  }
  return interpolate(template, params);
}
