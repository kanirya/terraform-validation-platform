using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Serializes health/readiness responses for the platform's <c>/health</c> and
/// <c>/health/ready</c> endpoints (Requirements 5.1, 5.2, 5.3, 5.4).
///
/// The default ASP.NET Core writers are not used because neither is acceptable here:
///   * the built-in plain-text writer emits only the aggregate status, so a caller cannot tell
///     <em>which</em> dependency is down (Requirement 5.3);
///   * a naive JSON dump of <see cref="HealthReport"/> would echo each entry's
///     <c>Exception</c> and <c>Data</c>, and dependency-connection failures routinely carry the
///     connection string (host, user, <c>Password=</c>) in the exception message
///     (Requirement 5.4).
///
/// So this writer is an allow-list: for every dependency it emits only the check <b>name</b>, its
/// <b>status</b>, an optional <b>description</b> passed through
/// <see cref="SecretScrubber.ScrubText"/> and truncated, and the exception <b>type name</b> (never
/// the exception message, stack trace, or data bag).
///
/// Readiness semantics: <c>ready</c> is true if and only if <em>every</em> reported dependency is
/// <see cref="HealthStatus.Healthy"/>. Degraded counts as unavailable — a partially reachable
/// dependency is not something traffic should be routed onto. The liveness endpoint filters all
/// dependency checks out, so it reports an empty dependency set and is therefore always ready
/// while the process is running (Requirement 5.1).
/// </summary>
public static class HealthResponseWriter
{
    /// <summary>Content type used for both endpoints.</summary>
    public const string ContentType = "application/json; charset=utf-8";

    /// <summary>
    /// Upper bound on an emitted description. Descriptions come from third-party checks, so they
    /// are scrubbed <em>and</em> clipped to keep the leak surface small.
    /// </summary>
    private const int MaxDescriptionLength = 200;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Writes the health payload for <paramref name="report"/> to the response body. Suitable as a
    /// <c>HealthCheckOptions.ResponseWriter</c> for both the liveness and readiness endpoints.
    /// </summary>
    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.ContentType = ContentType;
        return context.Response.WriteAsync(Serialize(report), context.RequestAborted);
    }

    /// <summary>Serializes the credential-free payload for <paramref name="report"/>.</summary>
    public static string Serialize(HealthReport report) =>
        JsonSerializer.Serialize(BuildPayload(report), SerializerOptions);

    /// <summary>
    /// Projects <paramref name="report"/> onto the credential-free payload shape. Pure and
    /// side-effect free so it can be exercised directly by unit and property tests.
    /// </summary>
    public static HealthPayload BuildPayload(HealthReport report)
    {
        var entries = report.Entries ?? new Dictionary<string, HealthReportEntry>();

        var dependencies = entries
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new HealthDependency(
                Name: entry.Key,
                Status: entry.Value.Status.ToString(),
                Description: Sanitize(entry.Value.Description),
                ErrorType: entry.Value.Exception?.GetType().Name))
            .ToList();

        var unavailable = entries
            .Where(entry => entry.Value.Status != HealthStatus.Healthy)
            .Select(entry => entry.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        return new HealthPayload(
            Status: unavailable.Count == 0 ? nameof(HealthStatus.Healthy) : report.Status.ToString(),
            Ready: unavailable.Count == 0,
            Unavailable: unavailable,
            Dependencies: dependencies);
    }

    /// <summary>
    /// Scrubs then clips a free-text description. Returns <c>null</c> for blank input so the field
    /// is omitted from the payload entirely.
    /// </summary>
    private static string? Sanitize(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var scrubbed = SecretScrubber.ScrubText(description);
        if (string.IsNullOrWhiteSpace(scrubbed))
        {
            return null;
        }

        return scrubbed.Length <= MaxDescriptionLength
            ? scrubbed
            : string.Concat(scrubbed.AsSpan(0, MaxDescriptionLength), "…");
    }
}

/// <summary>
/// One dependency line in a health response. Deliberately narrow: no exception message, no stack
/// trace, no check <c>Data</c> bag, no connection details (Requirement 5.4).
/// </summary>
/// <param name="Name">Registered health-check name, e.g. <c>postgresql</c> or <c>redis</c>.</param>
/// <param name="Status">Health status name (<c>Healthy</c>/<c>Degraded</c>/<c>Unhealthy</c>).</param>
/// <param name="Description">Scrubbed, truncated description; omitted when absent.</param>
/// <param name="ErrorType">Exception type name when the check faulted; omitted otherwise.</param>
public sealed record HealthDependency(
    string Name,
    string Status,
    string? Description,
    string? ErrorType);

/// <summary>
/// Body emitted by <c>/health</c> and <c>/health/ready</c>.
/// </summary>
/// <param name="Status">Aggregate status name.</param>
/// <param name="Ready">True if and only if every reported dependency is healthy.</param>
/// <param name="Unavailable">Names of the dependencies that are not healthy (Requirement 5.3).</param>
/// <param name="Dependencies">Per-dependency detail, ordinal-ordered by name.</param>
public sealed record HealthPayload(
    string Status,
    bool Ready,
    IReadOnlyList<string> Unavailable,
    IReadOnlyList<HealthDependency> Dependencies);
