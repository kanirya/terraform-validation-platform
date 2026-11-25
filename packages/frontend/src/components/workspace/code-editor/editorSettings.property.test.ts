// Feature: vscode-grade-editor, Property 16: Editor Settings Application
// Validates: Requirements 11.2
//
// Over arbitrary EditorSettings (random theme string, random finite fontSize, random tabSize,
// random keymap including invalid values, arbitrary layout map), the pure mapping
// `editorSettingsToMonacoOptions(settings)` must reflect the settings exactly:
//   - options.theme === settings.theme
//   - options.fontSize === settings.fontSize
//   - options.tabSize === settings.tabSize
//   - options.keymap === normalizeKeymap(settings.keymap) — one of default|vim|emacs, defaulting to
//     'default' for unknown values.

import { describe, it, expect } from 'vitest';
import fc from 'fast-check';
import type { EditorSettings } from '../../../api/editor';
import {
  editorSettingsToMonacoOptions,
  normalizeKeymap,
  mergeEditorSettings,
  DEFAULT_EDITOR_SETTINGS,
  EDITOR_KEYMAPS,
} from './editorSettings';

/**
 * Arbitrary keymap that mixes the three supported values with arbitrary strings, so the generator
 * exercises both the valid and the "unknown value → default" branches of `normalizeKeymap`.
 */
const keymapArb: fc.Arbitrary<string> = fc.oneof(
  fc.constantFrom(...EDITOR_KEYMAPS),
  fc.string()
);

/** Arbitrary EditorSettings with a random theme, finite numeric sizes, mixed keymap, and layout. */
const settingsArb: fc.Arbitrary<EditorSettings> = fc.record({
  theme: fc.string(),
  fontSize: fc.float({ noNaN: true, noDefaultInfinity: true }),
  tabSize: fc.integer(),
  keymap: keymapArb,
  layout: fc.dictionary(fc.string(), fc.float({ noNaN: true, noDefaultInfinity: true })),
});

describe('Property 16: Editor Settings Application', () => {
  it('maps settings to Monaco options exactly, normalizing the keymap', () => {
    fc.assert(
      fc.property(settingsArb, (settings) => {
        const options = editorSettingsToMonacoOptions(settings);

        expect(options.theme).toBe(settings.theme);
        expect(options.fontSize).toBe(settings.fontSize);
        expect(options.tabSize).toBe(settings.tabSize);
        expect(options.keymap).toBe(normalizeKeymap(settings.keymap));

        // The normalized keymap is always one of the supported values.
        expect(EDITOR_KEYMAPS).toContain(options.keymap);
      }),
      { numRuns: 200 }
    );
  });

  it('normalizeKeymap returns supported values verbatim and defaults unknowns to "default"', () => {
    fc.assert(
      fc.property(keymapArb, (keymap) => {
        const normalized = normalizeKeymap(keymap);
        if ((EDITOR_KEYMAPS as readonly string[]).includes(keymap)) {
          expect(normalized).toBe(keymap);
        } else {
          expect(normalized).toBe('default');
        }
      }),
      { numRuns: 200 }
    );
  });

  it('mergeEditorSettings fills missing/invalid fields with the documented defaults', () => {
    fc.assert(
      fc.property(
        fc.record(
          {
            theme: fc.option(fc.string(), { nil: undefined }),
            fontSize: fc.option(fc.oneof(fc.float(), fc.constant(Number.NaN)), { nil: undefined }),
            tabSize: fc.option(fc.integer(), { nil: undefined }),
            keymap: fc.option(keymapArb, { nil: undefined }),
          },
          { requiredKeys: [] }
        ),
        (partial) => {
          const merged = mergeEditorSettings(partial as Partial<EditorSettings>);

          // Theme: non-empty string kept, otherwise default.
          if (typeof partial.theme === 'string' && partial.theme.length > 0) {
            expect(merged.theme).toBe(partial.theme);
          } else {
            expect(merged.theme).toBe(DEFAULT_EDITOR_SETTINGS.theme);
          }

          // fontSize: finite number kept, otherwise default.
          if (typeof partial.fontSize === 'number' && Number.isFinite(partial.fontSize)) {
            expect(merged.fontSize).toBe(partial.fontSize);
          } else {
            expect(merged.fontSize).toBe(DEFAULT_EDITOR_SETTINGS.fontSize);
          }

          // tabSize: finite number kept, otherwise default.
          if (typeof partial.tabSize === 'number' && Number.isFinite(partial.tabSize)) {
            expect(merged.tabSize).toBe(partial.tabSize);
          } else {
            expect(merged.tabSize).toBe(DEFAULT_EDITOR_SETTINGS.tabSize);
          }

          // keymap is always normalized to a supported value.
          expect(merged.keymap).toBe(normalizeKeymap(partial.keymap));
          expect(EDITOR_KEYMAPS).toContain(merged.keymap);
        }
      ),
      { numRuns: 200 }
    );
  });
});
