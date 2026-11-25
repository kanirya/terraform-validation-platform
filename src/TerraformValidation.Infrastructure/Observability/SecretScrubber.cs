using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Central redaction helper used by every outbound diagnostic surface (error-tracker payloads
/// today; health/readiness serialization next) so <c>Managed_Secret</c> values and connection
/// credentials never leave the process (Requirements 4.4, 5.4).
///
/// Three complementary layers, because no single one is sufficient:
///
/// 1. <b>Name-based</b> (<see cref="IsSensitiveName"/>) — any field/tag/header whose <em>name</em>
///    looks secret-bearing has its value replaced wholesale. This mirrors the auditable deny-list
///    concept already used for the terminal sandbox
///    (<c>PortaPtySession.DeniedSecretEnvFragments</c>).
/// 2. <b>Value-shape based</b> (<see cref="ScrubText"/>) — well-known secret shapes (connection
///    string <c>Password=</c>, <c>Bearer</c> tokens, <c>sk-</c> provider keys, AWS access key ids,
///    JWTs, PEM private keys, URL userinfo) are redacted wherever they appear in free text, which
///    is where exception messages tend to leak credentials.
/// 3. <b>Known-value based</b> (<see cref="RegisterSensitiveValue"/>) — secret material the process
///    already holds (configured API keys, connection strings, the Sentry DSN itself) is registered
///    once at startup and redacted by exact substring match, catching opaque random values that no
///    pattern can recognise.
///
/// All entry points are allocation-light, thread-safe, and total: they never throw, because a
/// scrubber that throws would either drop diagnostics or (worse) let unscrubbed data through.
/// </summary>
public static class SecretScrubber
{
    /// <summary>Replacement text substituted for any redacted value.</summary>
    public const string Redacted = "[redacted]";

    /// <summary>
    /// Shortest value accepted by <see cref="RegisterSensitiveValue"/>. Short values (e.g. "dev")
    /// would match everywhere and redact benign text, so they are ignored — the name- and
    /// shape-based layers still cover them.
    /// </summary>
    private const int MinimumTrackedLength = 8;

    /// <summary>Upper bound on tracked values so a misconfigured caller cannot grow memory without limit.</summary>
    private const int MaxTrackedValues = 512;

    private static readonly TimeSpan RegexBudget = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Case-insensitive substring fragments that mark a field name as secret-bearing. Kept
    /// deliberately broad: a false positive costs one redacted diagnostic field, a false negative
    /// costs a leaked secret.
    /// </summary>
    public static readonly IReadOnlyList<string> SensitiveNameFragments = new[]
    {
        // Generic secret vocabulary.
        "SECRET", "TOKEN", "PASSWORD", "PASSWD", "PWD", "APIKEY", "API_KEY", "API-KEY",
        "CREDENTIAL", "PRIVATE_KEY", "PRIVATEKEY", "AUTHORIZATION", "COOKIE", "SET-COOKIE",
        // Connection strings and database credentials.
        "CONNECTIONSTRING", "CONNECTION_STRING", "DATABASE_URL", "PGPASSWORD",
        // Envelope-encryption material.
        "DEK", "KEK", "CIPHERTEXT", "AUTH_TAG", "AUTHTAG",
        // Cloud / provider credentials and error-tracking DSN.
        "AWS_SECRET", "AZURE_CLIENT_SECRET", "SENTRY_DSN", "SENTRYDSN", "DSN",
        "OPENAI", "ANTHROPIC", "DEEPSEEK", "GEMINI",
    };

    private static readonly ConcurrentDictionary<string, byte> TrackedValues = new(StringComparer.Ordinal);

    // key=value / key: value pairs in free text (connection strings, JSON, query strings, logs).
    private static readonly Regex KeyedSecretPattern = new(
        @"(?<key>password|passwd|pwd|secret|api[_-]?key|apikey|access[_-]?key|client[_-]?secret|token|authorization|dsn)(?<sep>\s*[:=]\s*)(?<quote>""|')?(?<value>[^""'\s;,&}]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexBudget);

    // Authorization: Bearer <token> / Basic <base64>.
    private static readonly Regex AuthSchemePattern = new(
        @"\b(?<scheme>Bearer|Basic)\s+[A-Za-z0-9\-._~+/=]{8,}",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexBudget);

    // Provider API keys: OpenAI/Anthropic (sk-, sk-ant-), Slack (xox*), GitHub (ghp_/gho_), GitLab (glpat-).
    private static readonly Regex ProviderKeyPattern = new(
        @"\b(?:sk-[A-Za-z0-9\-_]{8,}|xox[abpsr]-[A-Za-z0-9\-]{8,}|gh[pousr]_[A-Za-z0-9]{8,}|glpat-[A-Za-z0-9\-_]{8,})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexBudget);

    // AWS long-term and temporary access key ids.
    private static readonly Regex AwsAccessKeyPattern = new(
        @"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexBudget);

    // Compact JWTs (session tokens, id tokens).
    private static readonly Regex JwtPattern = new(
        @"\beyJ[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]{4,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexBudget);

    // PEM-encoded private keys.
    private static readonly Regex PemPrivateKeyPattern = new(
        @"-----BEGIN[^-]{0,40}PRIVATE KEY-----[\s\S]{0,8000}?-----END[^-]{0,40}PRIVATE KEY-----",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexBudget);

    // URL userinfo: scheme://user:password@host (Sentry DSNs, postgres:// URLs, redis:// URLs).
    private static readonly Regex UrlCredentialsPattern = new(
        @"(?<scheme>[A-Za-z][A-Za-z0-9+.\-]{1,20})://(?<user>[^:/?#\s@]{1,200}):(?<password>[^@/?#\s]{1,400})@",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexBudget);

    /// <summary>
    /// Registers a known secret value so it is redacted by exact substring match wherever it
    /// appears in a diagnostic payload. Null, blank, and short values are ignored.
    /// </summary>
    public static void RegisterSensitiveValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var trimmed = value.Trim();
        if (trimmed.Length < MinimumTrackedLength || TrackedValues.Count >= MaxTrackedValues)
        {
            return;
        }

        TrackedValues.TryAdd(trimmed, 0);
    }

    /// <summary>
    /// Sweeps <paramref name="configuration"/> and registers the value of every entry whose key
    /// path contains a secret-bearing segment (e.g. <c>Jwt:Secret</c>, <c>Ai:OpenAiApiKey</c>,
    /// <c>ConnectionStrings:PostgreSQL</c>, <c>Secrets:*</c>). Called once at startup so the
    /// process's own secret material can never be transmitted to the error tracker verbatim.
    /// </summary>
    public static void RegisterSensitiveConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        foreach (var (key, value) in configuration.AsEnumerable())
        {
            if (value is null || !IsSensitiveName(key))
            {
                continue;
            }

            RegisterSensitiveValue(value);
        }
    }

    /// <summary>Number of registered known secret values. Exposed for diagnostics and tests.</summary>
    public static int TrackedValueCount => TrackedValues.Count;

    /// <summary>
    /// Returns <c>true</c> when <paramref name="name"/> (a field, tag, header, or configuration key
    /// path) matches a known secret-bearing fragment and therefore must have its value redacted
    /// regardless of content.
    /// </summary>
    public static bool IsSensitiveName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var fragment in SensitiveNameFragments)
        {
            if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns <paramref name="text"/> with every registered secret value and every recognised
    /// secret shape replaced by <see cref="Redacted"/>. Returns the input unchanged when there is
    /// nothing to redact; returns <see cref="Redacted"/> (fail-closed) if redaction itself cannot
    /// complete.
    /// </summary>
    public static string? ScrubText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        try
        {
            var result = text;

            // Layer 3 — exact known values first: the cheapest and most precise redaction.
            foreach (var tracked in TrackedValues.Keys)
            {
                if (result.Contains(tracked, StringComparison.Ordinal))
                {
                    result = result.Replace(tracked, Redacted, StringComparison.Ordinal);
                }
            }

            // Layer 2 — value shapes.
            result = PemPrivateKeyPattern.Replace(result, Redacted);
            result = UrlCredentialsPattern.Replace(result, m =>
                $"{m.Groups["scheme"].Value}://{m.Groups["user"].Value}:{Redacted}@");
            result = KeyedSecretPattern.Replace(result, m =>
                string.Concat(
                    m.Groups["key"].Value,
                    m.Groups["sep"].Value,
                    m.Groups["quote"].Value,
                    Redacted,
                    m.Groups["quote"].Value));
            result = AuthSchemePattern.Replace(result, m => $"{m.Groups["scheme"].Value} {Redacted}");
            result = ProviderKeyPattern.Replace(result, Redacted);
            result = AwsAccessKeyPattern.Replace(result, Redacted);
            result = JwtPattern.Replace(result, Redacted);

            return result;
        }
        catch (RegexMatchTimeoutException)
        {
            // Pathological input: drop the content rather than risk transmitting a secret.
            return Redacted;
        }
        catch (Exception)
        {
            return Redacted;
        }
    }

    /// <summary>
    /// Scrubs a name/value pair. A secret-bearing <paramref name="name"/> redacts the value
    /// outright; otherwise the value's text form is scrubbed. Returns the original instance when
    /// nothing changed, so callers can skip a write.
    /// </summary>
    public static object? ScrubValue(string? name, object? value)
    {
        if (IsSensitiveName(name))
        {
            return value is null ? null : Redacted;
        }

        switch (value)
        {
            case null:
                return null;
            case string text:
                var scrubbedText = ScrubText(text);
                return string.Equals(scrubbedText, text, StringComparison.Ordinal) ? value : scrubbedText;
            case bool or char or DateTime or DateTimeOffset or TimeSpan or Guid:
                return value;
            case IFormattable formattable when value.GetType().IsPrimitive || value is decimal:
                _ = formattable;
                return value;
        }

        // Complex values: scrub their rendered form, but only substitute when something changed so
        // structured payloads keep their shape in the common case.
        var rendered = value is IFormattable f
            ? f.ToString(null, CultureInfo.InvariantCulture)
            : value.ToString();
        if (rendered is null)
        {
            return value;
        }

        var scrubbedRender = ScrubText(rendered);
        return string.Equals(scrubbedRender, rendered, StringComparison.Ordinal) ? value : scrubbedRender;
    }

    /// <summary>Clears registered values. Test-only seam; not used by production code paths.</summary>
    internal static void ResetTrackedValues() => TrackedValues.Clear();
}
