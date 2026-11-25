using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Maps the platform's health surface (Requirements 5.1, 5.2, 5.3, 5.4):
///
///   * <c>GET /health</c> — liveness. Filters <em>every</em> registered check out
///     (<c>Predicate = _ =&gt; false</c>), so it answers "is this process up and serving?" and
///     nothing else. It stays healthy while the process runs even when PostgreSQL or Redis is
///     down, which is what an orchestrator's liveness probe needs — restarting the API because a
///     database is unreachable only removes capacity (Requirement 5.1).
///   * <c>GET /health/ready</c> — readiness. Runs only checks tagged
///     <see cref="ReadinessTag"/> (PostgreSQL + Redis) and reports ready only when all of them are
///     healthy, listing each unavailable dependency by name (Requirements 5.2, 5.3).
///   * <c>GET /healthz</c> — preserved verbatim (all checks, default plain-text writer) for
///     backward compatibility with existing probes, compose files, and load-balancer config.
///
/// Both new endpoints serialize through <see cref="HealthResponseWriter"/>, which emits only
/// name + status + scrubbed description and never an exception message, data bag, or connection
/// string (Requirement 5.4).
///
/// The dependency checks themselves are registered by the API host (that is where the
/// <c>AspNetCore.HealthChecks.Npgsql</c>/<c>.Redis</c> packages live); it must tag them with
/// <see cref="ReadinessTag"/> and name them <see cref="PostgresCheckName"/> /
/// <see cref="RedisCheckName"/> so the readiness filter and payload line up.
/// </summary>
public static class PlatformHealthChecks
{
    /// <summary>Tag marking a health check as a readiness dependency.</summary>
    public const string ReadinessTag = "ready";

    /// <summary>Registered name of the PostgreSQL readiness check, as it appears in the payload.</summary>
    public const string PostgresCheckName = "postgresql";

    /// <summary>Registered name of the Redis readiness check, as it appears in the payload.</summary>
    public const string RedisCheckName = "redis";

    /// <summary>Liveness endpoint path.</summary>
    public const string LivenessPath = "/health";

    /// <summary>Readiness endpoint path.</summary>
    public const string ReadinessPath = "/health/ready";

    /// <summary>Legacy endpoint path, retained for backward compatibility.</summary>
    public const string LegacyPath = "/healthz";

    /// <summary>
    /// Maps <c>/health</c>, <c>/health/ready</c>, and the legacy <c>/healthz</c>.
    /// </summary>
    public static WebApplication MapPlatformHealthChecks(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapHealthChecks(LivenessPath, LivenessOptions());
        app.MapHealthChecks(ReadinessPath, ReadinessOptions());

        // Unchanged legacy behavior: all checks, framework plain-text writer.
        app.MapHealthChecks(LegacyPath);

        return app;
    }

    /// <summary>
    /// Liveness options: no dependency checks are executed, so the report is always an empty,
    /// healthy set while the process is able to serve the request.
    /// </summary>
    public static HealthCheckOptions LivenessOptions() => new()
    {
        Predicate = _ => false,
        ResponseWriter = HealthResponseWriter.WriteAsync,
        AllowCachingResponses = false,
    };

    /// <summary>
    /// Readiness options: run the <see cref="ReadinessTag"/>-tagged dependency checks and answer
    /// 503 unless every one of them is healthy. Degraded is mapped to 503 as well, since the
    /// endpoint gates traffic and "ready" is defined as all-dependencies-healthy.
    /// </summary>
    public static HealthCheckOptions ReadinessOptions()
    {
        var options = new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(ReadinessTag, StringComparer.OrdinalIgnoreCase),
            ResponseWriter = HealthResponseWriter.WriteAsync,
            AllowCachingResponses = false,
        };

        options.ResultStatusCodes[HealthStatus.Healthy] = StatusCodes.Status200OK;
        options.ResultStatusCodes[HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable;
        options.ResultStatusCodes[HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable;

        return options;
    }
}
