import { describe, it, expect, vi } from 'vitest';
import type { SearchMatch } from '../../../api/editor';
import {
  isSearchUnavailableError,
  performContentSearch,
} from './ContentSearchPanel';

// Validates: Requirements 6.3, 6.5, 6.6 (content matching + result fields + no-results state)
// and the 503 "search-unavailable" graceful-degradation behavior.

const match = (over: Partial<SearchMatch> = {}): SearchMatch => ({
  path: 'main.tf',
  line: 3,
  column: 1,
  preview: 'resource "aws_s3_bucket" "b" {',
  ...over,
});

describe('isSearchUnavailableError', () => {
  it('detects the backend 503 response', () => {
    expect(isSearchUnavailableError(new Error('API 503: search-unavailable'))).toBe(true);
  });

  it('detects the search-unavailable marker regardless of status text', () => {
    expect(isSearchUnavailableError(new Error('ripgrep search-unavailable on host'))).toBe(true);
  });

  it('does not treat other failures as unavailable', () => {
    expect(isSearchUnavailableError(new Error('API 500: boom'))).toBe(false);
    expect(isSearchUnavailableError(new Error('Network down'))).toBe(false);
    expect(isSearchUnavailableError(null)).toBe(false);
  });
});

describe('performContentSearch', () => {
  it('returns idle for empty/whitespace queries without calling the API', async () => {
    const search = vi.fn((_query: string, _max?: number) => Promise.resolve<SearchMatch[]>([]));
    expect(await performContentSearch(search, '')).toEqual({ status: 'idle' });
    expect(await performContentSearch(search, '   ')).toEqual({ status: 'idle' });
    expect(search).not.toHaveBeenCalled();
  });

  it('returns results with path/line/preview when the API yields matches', async () => {
    const matches = [match(), match({ path: 'vpc.tf', line: 10 })];
    const search = vi.fn().mockResolvedValue(matches);

    const state = await performContentSearch(search, 'aws', 50);

    expect(state).toEqual({ status: 'results', matches });
    expect(search).toHaveBeenCalledWith('aws', 50);
    if (state.status === 'results') {
      for (const m of state.matches) {
        expect(typeof m.path).toBe('string');
        expect(typeof m.line).toBe('number');
        expect(m.preview).not.toBeNull();
      }
    }
  });

  it('trims the query before searching', async () => {
    const search = vi.fn().mockResolvedValue([]);
    await performContentSearch(search, '  bucket  ');
    expect(search).toHaveBeenCalledWith('bucket', undefined);
  });

  it('returns the empty (no-results) state when the API yields no matches', async () => {
    const search = vi.fn().mockResolvedValue([]);
    expect(await performContentSearch(search, 'nomatch')).toEqual({ status: 'empty' });
  });

  it('maps a 503 response to the unavailable state', async () => {
    const search = vi.fn().mockRejectedValue(new Error('API 503: search-unavailable'));
    expect(await performContentSearch(search, 'aws')).toEqual({ status: 'unavailable' });
  });

  it('maps other failures to the error state', async () => {
    const search = vi.fn().mockRejectedValue(new Error('API 500: boom'));
    expect(await performContentSearch(search, 'aws')).toEqual({
      status: 'error',
      message: 'API 500: boom',
    });
  });
});
