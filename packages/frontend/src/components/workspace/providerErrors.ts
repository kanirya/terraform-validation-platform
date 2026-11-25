/**
 * Builds a descriptive, markdown-formatted error message for a failed AI model
 * provider call and suggests switching to an alternative provider.
 *
 * Validates Requirement 12.6: when the selected Model_Provider returns an error
 * (rate limit, invalid key, service unavailable), display a descriptive error
 * message and suggest switching to an alternative provider.
 */
export function buildProviderErrorMessage(err: unknown): string {
  const raw: string =
    (err as { message?: string } | null | undefined)?.message ?? 'Unknown error';

  let reason = 'The AI provider returned an error.';
  if (/\b429\b|rate.?limit|too many requests/i.test(raw)) {
    reason = '**Rate limit reached** for the current AI provider.';
  } else if (/\b401\b|\b403\b|invalid.*key|unauthor|api key/i.test(raw)) {
    reason = '**Invalid or missing API key** for the current AI provider.';
  } else if (/\b503\b|\b502\b|unavailable|service.*down|timeout/i.test(raw)) {
    reason = 'The current AI provider is **temporarily unavailable**.';
  }

  return `⚠️ ${reason}\n\n\`${raw}\`\n\n**Suggestion:** switch to an alternative model provider (Claude, GPT, DeepSeek, or Gemini) using the model selector, then retry your request.`;
}
