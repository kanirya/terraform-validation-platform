import { describe, it, expect } from 'vitest';
import { translate, interpolate, type MessageCatalog } from './translate';
import { en } from './messages/en';

// Unit tests for the pure i18n primitives that back the message-catalog localization
// mechanism (Requirement 25.7). No React/DOM needed — runs in the default node environment.

const catalog: MessageCatalog = {
  'greeting.hello': 'Hello',
  'greeting.named': 'Hello, {name}!',
  'count.items': '{count} of {total} items',
};

describe('interpolate', () => {
  it('returns the template unchanged when no params are given', () => {
    expect(interpolate('Hello, {name}!')).toBe('Hello, {name}!');
  });

  it('substitutes named placeholders', () => {
    expect(interpolate('Hello, {name}!', { name: 'Ada' })).toBe('Hello, Ada!');
  });

  it('substitutes numeric params and multiple placeholders', () => {
    expect(interpolate('{count} of {total} items', { count: 2, total: 5 })).toBe('2 of 5 items');
  });

  it('leaves unknown placeholders intact so missing data is visible', () => {
    expect(interpolate('Hi {name} from {place}', { name: 'Ada' })).toBe('Hi Ada from {place}');
  });
});

describe('translate', () => {
  it('resolves a known key', () => {
    expect(translate(catalog, 'greeting.hello')).toBe('Hello');
  });

  it('interpolates params for a known key', () => {
    expect(translate(catalog, 'greeting.named', { name: 'Grace' })).toBe('Hello, Grace!');
  });

  it('falls back to the key itself when it is missing', () => {
    expect(translate(catalog, 'does.not.exist')).toBe('does.not.exist');
  });

  it('interpolates params into the fallback key text', () => {
    expect(translate(catalog, 'missing {name}', { name: 'x' })).toBe('missing x');
  });

  it('resolves keys required by the studio states from the English catalog', () => {
    expect(translate(en, 'studio.empty.title')).toBe(en['studio.empty.title']);
    expect(translate(en, 'studio.loading.title')).toBe(en['studio.loading.title']);
  });
});
