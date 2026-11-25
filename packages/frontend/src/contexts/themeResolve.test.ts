import { describe, it, expect } from 'vitest';
import { resolveTheme, normalizePreference } from './themeResolve';

// Unit tests for the pure theme-resolution helpers (Requirements 19.1, 19.2).

describe('resolveTheme', () => {
  it('returns the explicit preference regardless of OS setting', () => {
    expect(resolveTheme('light', true)).toBe('light');
    expect(resolveTheme('light', false)).toBe('light');
    expect(resolveTheme('dark', true)).toBe('dark');
    expect(resolveTheme('dark', false)).toBe('dark');
  });

  it('defers to the OS preference when set to system (19.2)', () => {
    expect(resolveTheme('system', true)).toBe('dark');
    expect(resolveTheme('system', false)).toBe('light');
  });
});

describe('normalizePreference', () => {
  it('passes through valid preferences', () => {
    expect(normalizePreference('light')).toBe('light');
    expect(normalizePreference('dark')).toBe('dark');
    expect(normalizePreference('system')).toBe('system');
  });

  it('defaults unknown/empty values to system (OS-preference default)', () => {
    expect(normalizePreference(null)).toBe('system');
    expect(normalizePreference(undefined)).toBe('system');
    expect(normalizePreference('')).toBe('system');
    expect(normalizePreference('bogus')).toBe('system');
  });
});
