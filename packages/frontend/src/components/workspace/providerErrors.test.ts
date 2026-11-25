import { describe, it, expect } from 'vitest';
import { buildProviderErrorMessage } from './providerErrors';

// Validates: Requirement 12.6 — descriptive provider error + switch suggestion.
describe('buildProviderErrorMessage', () => {
  it('always suggests switching to an alternative provider', () => {
    const msg = buildProviderErrorMessage(new Error('boom'));
    expect(msg).toMatch(/switch to an alternative model provider/i);
    expect(msg).toMatch(/Claude, GPT, DeepSeek, or Gemini/);
  });

  it('detects rate limit (HTTP 429) errors', () => {
    const msg = buildProviderErrorMessage(new Error('API 429: rate limit exceeded'));
    expect(msg).toMatch(/rate limit reached/i);
  });

  it('detects invalid / missing API key (HTTP 401/403) errors', () => {
    expect(buildProviderErrorMessage(new Error('API 401: unauthorized'))).toMatch(
      /invalid or missing api key/i,
    );
    expect(buildProviderErrorMessage(new Error('API 403: forbidden'))).toMatch(
      /invalid or missing api key/i,
    );
  });

  it('detects service unavailable (HTTP 503) errors', () => {
    const msg = buildProviderErrorMessage(new Error('API 503: service unavailable'));
    expect(msg).toMatch(/temporarily unavailable/i);
  });

  it('includes the raw error text for context', () => {
    const msg = buildProviderErrorMessage(new Error('API 500: something broke'));
    expect(msg).toContain('API 500: something broke');
  });

  it('falls back to a generic message and never throws on missing message', () => {
    const msg = buildProviderErrorMessage(null);
    expect(msg).toMatch(/Unknown error/);
    expect(msg).toMatch(/switch to an alternative model provider/i);
  });
});
