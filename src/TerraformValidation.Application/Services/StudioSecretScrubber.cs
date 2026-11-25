using System.Collections;

namespace TerraformValidation.Application.Services;

/// <summary>
/// Pure, dependency-free redaction of secret and credential values from arbitrary payloads before
/// they are written to an audit entry or emitted as telemetry (Requirements 25.3, 25.4;
/// Property 47).
///
/// <para>
/// A value is considered secret when its property key is either (a) declared sensitive by the
/// resource schema — supplied by the caller via <c>sensitiveKeys</c> — or (b) matches one of the
/// well-known credential name fragments below (e.g. <c>password</c>, <c>secret</c>, <c>token</c>).
/// Matching is case-insensitive and substring-based so provider-prefixed variants
/// (<c>db_password</c>, <c>aws_secret_access_key</c>, ...) are caught by construction.
/// </para>
///
/// <para>
/// Scrubbing is applied recursively so a secret nested inside a map or list value is redacted too,
/// and the redaction marker replaces the value rather than dropping the key, so the shape of the
/// payload (and therefore its usefulness for observability) is preserved while the secret itself
/// never leaves the process. The method is side-effect free: it returns new collections and never
/// mutates its inputs.
/// </para>
/// </summary>
public static class StudioSecretScrubber
{
    /// <summary>The placeholder substituted for any redacted secret value.</summary>
    public const string RedactionMarker = "***REDACTED***";

    /// <summary>
    /// Case-insensitive substring fragments that mark a property key as carrying a credential or
    /// secret. Kept deliberately targeted (no bare <c>key</c>/<c>auth</c>) so non-secret properties
    /// such as <c>public_key</c> or <c>author</c> are not needlessly redacted. Schema-declared
    /// sensitive keys are the authoritative signal; these fragments are defense-in-depth for
    /// payloads assembled without a schema in hand.
    /// </summary>
    public static readonly IReadOnlyList<string> SecretKeyFragments = new[]
    {
        "password",
        "passwd",
        "passphrase",
        "secret",
        "token",
        "apikey",
        "api_key",
        "access_key",
        "accesskey",
        "secret_key",
        "secretkey",
        "private_key",
        "privatekey",
        "credential",
        "client_secret",
        "connection_string",
        "connectionstring",
    };

    /// <summary>
    /// Returns <c>true</c> when the property <paramref name="key"/> should be treated as secret,
    /// either because the caller-supplied <paramref name="sensitiveKeys"/> set contains it
    /// (schema-driven) or because it matches a known credential name fragment.
    /// </summary>
    public static bool IsSecretKey(string? key, IReadOnlySet<string>? sensitiveKeys = null)
    {
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (sensitiveKeys is not null && sensitiveKeys.Contains(key))
        {
            return true;
        }

        foreach (var fragment in SecretKeyFragments)
        {
            if (key.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns a copy of <paramref name="payload"/> in which every secret-keyed value (see
    /// <see cref="IsSecretKey"/>) is replaced by <see cref="RedactionMarker"/>. Nested maps and
    /// lists are scrubbed recursively. Returns <c>null</c> when <paramref name="payload"/> is
    /// <c>null</c>. The input is never mutated.
    /// </summary>
    public static Dictionary<string, object?>? Scrub(
        IReadOnlyDictionary<string, object?>? payload,
        IReadOnlySet<string>? sensitiveKeys = null)
    {
        if (payload is null)
        {
            return null;
        }

        var result = new Dictionary<string, object?>(payload.Count);
        foreach (var (key, value) in payload)
        {
            result[key] = IsSecretKey(key, sensitiveKeys)
                ? RedactionMarker
                : ScrubValue(value, sensitiveKeys);
        }

        return result;
    }

    /// <summary>
    /// Convenience overload for the platform's <c>Dictionary&lt;string, object&gt;</c> audit-detail
    /// shape. Redacted values use the string marker, so the non-null element type is preserved.
    /// </summary>
    public static Dictionary<string, object>? ScrubDetails(
        IReadOnlyDictionary<string, object>? details,
        IReadOnlySet<string>? sensitiveKeys = null)
    {
        if (details is null)
        {
            return null;
        }

        var result = new Dictionary<string, object>(details.Count);
        foreach (var (key, value) in details)
        {
            result[key] = IsSecretKey(key, sensitiveKeys)
                ? RedactionMarker
                : ScrubValue(value, sensitiveKeys) ?? RedactionMarker;
        }

        return result;
    }

    /// <summary>
    /// Recursively scrubs a single value: dictionaries are scrubbed key-by-key, enumerables
    /// (other than strings) element-by-element, and scalars are returned unchanged. Only values
    /// reached through a secret key are redacted; a scalar on its own carries no key and so is
    /// preserved.
    /// </summary>
    private static object? ScrubValue(object? value, IReadOnlySet<string>? sensitiveKeys)
    {
        switch (value)
        {
            case null:
                return null;

            case string s:
                return s;

            case IReadOnlyDictionary<string, object?> nestedNullable:
                return Scrub(nestedNullable, sensitiveKeys);

            case IDictionary<string, object> nested:
            {
                var scrubbed = new Dictionary<string, object>(nested.Count);
                foreach (var (key, item) in nested)
                {
                    scrubbed[key] = IsSecretKey(key, sensitiveKeys)
                        ? RedactionMarker
                        : ScrubValue(item, sensitiveKeys) ?? RedactionMarker;
                }

                return scrubbed;
            }

            case IDictionary dictionary:
            {
                var scrubbed = new Dictionary<object, object?>(dictionary.Count);
                foreach (DictionaryEntry entry in dictionary)
                {
                    scrubbed[entry.Key] = IsSecretKey(entry.Key as string, sensitiveKeys)
                        ? RedactionMarker
                        : ScrubValue(entry.Value, sensitiveKeys);
                }

                return scrubbed;
            }

            case IEnumerable enumerable:
            {
                var scrubbed = new List<object?>();
                foreach (var item in enumerable)
                {
                    scrubbed.Add(ScrubValue(item, sensitiveKeys));
                }

                return scrubbed;
            }

            default:
                return value;
        }
    }
}
