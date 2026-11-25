using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Tests.Unit.Observability;

/// <summary>
/// Unit coverage for the health/readiness payload writer (Requirements 5.1, 5.2, 5.3, 5.4) and the
/// endpoint options that decide which checks each endpoint runs.
/// </summary>
public class HealthResponseWriterTests
{
    private static HealthReport Report(params (string Name, HealthStatus Status, string? Description, Exception? Exception)[] entries)
    {
        var dictionary = entries.ToDictionary(
            entry => entry.Name,
            entry => new HealthReportEntry(
                entry.Status,
                entry.Description,
                TimeSpan.FromMilliseconds(3),
                entry.Exception,
                data: null),
            StringComparer.Ordinal);

        return new HealthReport(dictionary, TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public void Liveness_report_with_no_dependency_checks_is_healthy_and_ready()
    {
        // /health filters every check out, so the report it serializes is empty (Requirement 5.1).
        var payload = HealthResponseWriter.BuildPayload(Report());

        Assert.True(payload.Ready);
        Assert.Equal("Healthy", payload.Status);
        Assert.Empty(payload.Unavailable);
        Assert.Empty(payload.Dependencies);
    }

    [Fact]
    public void Ready_only_when_every_dependency_is_healthy()
    {
        var payload = HealthResponseWriter.BuildPayload(Report(
            ("postgresql", HealthStatus.Healthy, null, null),
            ("redis", HealthStatus.Healthy, null, null)));

        Assert.True(payload.Ready);
        Assert.Empty(payload.Unavailable);
        Assert.Equal(["postgresql", "redis"], payload.Dependencies.Select(d => d.Name));
    }

    [Fact]
    public void Unreachable_dependency_is_reported_not_ready_and_named()
    {
        var payload = HealthResponseWriter.BuildPayload(Report(
            ("postgresql", HealthStatus.Healthy, null, null),
            ("redis", HealthStatus.Unhealthy, null, new TimeoutException("connect timeout"))));

        Assert.False(payload.Ready);
        Assert.Equal(["redis"], payload.Unavailable);
        Assert.Equal("Unhealthy", payload.Status);
        Assert.Equal("TimeoutException", payload.Dependencies.Single(d => d.Name == "redis").ErrorType);
    }

    [Fact]
    public void All_unavailable_dependencies_are_listed()
    {
        var payload = HealthResponseWriter.BuildPayload(Report(
            ("postgresql", HealthStatus.Unhealthy, null, null),
            ("redis", HealthStatus.Unhealthy, null, null)));

        Assert.False(payload.Ready);
        Assert.Equal(["postgresql", "redis"], payload.Unavailable);
    }

    [Fact]
    public void Degraded_dependency_counts_as_unavailable()
    {
        var payload = HealthResponseWriter.BuildPayload(Report(
            ("postgresql", HealthStatus.Degraded, null, null),
            ("redis", HealthStatus.Healthy, null, null)));

        Assert.False(payload.Ready);
        Assert.Equal(["postgresql"], payload.Unavailable);
    }

    [Fact]
    public void Response_excludes_connection_credentials_and_secret_values()
    {
        const string connectionString =
            "Host=db.internal;Database=platformdb;Username=platform;Password=sup3r-s3cret-value";
        SecretScrubber.RegisterSensitiveValue(connectionString);

        var json = HealthResponseWriter.Serialize(Report(
            ("postgresql", HealthStatus.Unhealthy, $"Failed to connect using {connectionString}",
                new InvalidOperationException($"28P01: password authentication failed ({connectionString})")),
            ("redis", HealthStatus.Unhealthy, "redis://platform:another-long-secret@cache.internal:6379",
                null)));

        Assert.DoesNotContain("sup3r-s3cret-value", json, StringComparison.Ordinal);
        Assert.DoesNotContain("another-long-secret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("28P01", json, StringComparison.Ordinal); // exception message never echoed
        Assert.Contains("postgresql", json, StringComparison.Ordinal);
        Assert.Contains("redis", json, StringComparison.Ordinal);

        // The emitted shape carries nothing beyond name/status/description/errorType.
        using var document = JsonDocument.Parse(json);
        foreach (var dependency in document.RootElement.GetProperty("dependencies").EnumerateArray())
        {
            var properties = dependency.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.All(properties, name =>
                Assert.Contains(name, new[] { "name", "status", "description", "errorType" }));
        }
    }

    [Fact]
    public void Liveness_options_run_no_dependency_checks_while_readiness_runs_tagged_ones()
    {
        var tagged = new HealthCheckRegistration(
            "postgresql", new AlwaysHealthyCheck(), HealthStatus.Unhealthy,
            tags: [PlatformHealthChecks.ReadinessTag]);
        var untagged = new HealthCheckRegistration(
            "self", new AlwaysHealthyCheck(), HealthStatus.Unhealthy, tags: null);

        var liveness = PlatformHealthChecks.LivenessOptions();
        Assert.False(liveness.Predicate!(tagged));
        Assert.False(liveness.Predicate!(untagged));

        var readiness = PlatformHealthChecks.ReadinessOptions();
        Assert.True(readiness.Predicate!(tagged));
        Assert.False(readiness.Predicate!(untagged));

        Assert.Equal(StatusCodes.Status200OK, readiness.ResultStatusCodes[HealthStatus.Healthy]);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, readiness.ResultStatusCodes[HealthStatus.Degraded]);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, readiness.ResultStatusCodes[HealthStatus.Unhealthy]);
    }

    private sealed class AlwaysHealthyCheck : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(HealthCheckResult.Healthy());
    }
}
