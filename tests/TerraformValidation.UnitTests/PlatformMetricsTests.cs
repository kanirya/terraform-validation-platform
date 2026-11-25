using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using TerraformValidation.Api.Middleware;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the platform metric instruments (Requirements 2.2, 2.3) and the HTTP middleware
/// that records them. Measurements are captured with a <see cref="MeterListener"/> attached to the
/// platform meter; each test uses a unique route/worker tag so concurrently-live meters with the
/// same name cannot cross-contaminate assertions.
/// </summary>
public class PlatformMetricsTests
{
    private sealed record Measurement(string Instrument, double Value, IReadOnlyDictionary<string, object?> Tags);

    /// <summary>Captures measurements published on the platform meter for the duration of a scope.</summary>
    private sealed class MetricRecorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<Measurement> _measurements = new();
        private readonly object _gate = new();

        public MetricRecorder()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == ObservabilityRegistration.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };

            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
                Add(instrument.Name, value, tags));
            _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
                Add(instrument.Name, value, tags));

            _listener.Start();
        }

        private void Add(string name, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var copy = new Dictionary<string, object?>(tags.Length);
            foreach (var tag in tags)
            {
                copy[tag.Key] = tag.Value;
            }

            lock (_gate)
            {
                _measurements.Add(new Measurement(name, value, copy));
            }
        }

        public IReadOnlyList<Measurement> ForTag(string instrument, string tagKey, string tagValue)
        {
            lock (_gate)
            {
                return _measurements
                    .Where(m => m.Instrument == instrument
                                && m.Tags.TryGetValue(tagKey, out var v)
                                && (v as string) == tagValue)
                    .ToList();
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public void RecordHttpRequest_RecordsCountAndDuration_AndNoErrorForSuccessStatus()
    {
        var route = $"api/v1/test/{Guid.NewGuid():N}";
        using var recorder = new MetricRecorder();
        using var metrics = new PlatformMetrics();

        metrics.RecordHttpRequest(route, "GET", statusCode: 200, durationMs: 12.5);

        var counts = recorder.ForTag(PlatformMetrics.HttpRequestCountName, "route", route);
        var durations = recorder.ForTag(PlatformMetrics.HttpRequestDurationName, "route", route);
        var errors = recorder.ForTag(PlatformMetrics.HttpRequestErrorsName, "route", route);

        Assert.Single(counts);
        Assert.Equal(1, counts[0].Value);
        Assert.Equal("GET", counts[0].Tags["method"]);
        Assert.Equal(200, counts[0].Tags["status_code"]);

        Assert.Single(durations);
        Assert.Equal(12.5, durations[0].Value);

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(500, false)]
    [InlineData(503, false)]
    [InlineData(200, true)]
    public void RecordHttpRequest_RecordsError_ForServerFailuresAndUnhandledExceptions(
        int statusCode, bool unhandledException)
    {
        var route = $"api/v1/test/{Guid.NewGuid():N}";
        using var recorder = new MetricRecorder();
        using var metrics = new PlatformMetrics();

        metrics.RecordHttpRequest(route, "POST", statusCode, durationMs: 3, unhandledException: unhandledException);

        var errors = recorder.ForTag(PlatformMetrics.HttpRequestErrorsName, "route", route);
        Assert.Single(errors);
        Assert.Equal(1, errors[0].Value);
    }

    [Fact]
    public void RecordHttpRequest_UsesUnknownRoute_WhenRouteIsMissing()
    {
        using var recorder = new MetricRecorder();
        using var metrics = new PlatformMetrics();

        metrics.RecordHttpRequest(route: null, method: "GET", statusCode: 404, durationMs: 1);

        var counts = recorder.ForTag(PlatformMetrics.HttpRequestCountName, "route", "unknown");
        Assert.NotEmpty(counts);
    }

    [Theory]
    [InlineData(true, PlatformMetrics.OutcomeSuccess)]
    [InlineData(false, PlatformMetrics.OutcomeFailure)]
    public void RecordWorkerOutcome_TagsSuccessAndFailure(bool success, string expectedOutcome)
    {
        var worker = $"Worker-{Guid.NewGuid():N}";
        using var recorder = new MetricRecorder();
        using var metrics = new PlatformMetrics();

        metrics.RecordWorkerOutcome(worker, success);

        var outcomes = recorder.ForTag(PlatformMetrics.WorkerOutcomeName, "worker", worker);
        Assert.Single(outcomes);
        Assert.Equal(1, outcomes[0].Value);
        Assert.Equal(expectedOutcome, outcomes[0].Tags["outcome"]);
    }

    [Fact]
    public async Task Middleware_RecordsRequest_TaggedByRouteTemplate()
    {
        var template = $"api/v1/workspaces/{{id}}/{Guid.NewGuid():N}";
        using var recorder = new MetricRecorder();
        using var metrics = new PlatformMetrics();

        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.SetEndpoint(new RouteEndpoint(
            _ => Task.CompletedTask,
            RoutePatternFactory.Parse(template),
            order: 0,
            new EndpointMetadataCollection(),
            displayName: "test"));

        var middleware = new HttpMetricsMiddleware(
            next: ctx =>
            {
                ctx.Response.StatusCode = 204;
                return Task.CompletedTask;
            },
            metrics);

        await middleware.InvokeAsync(context);

        var counts = recorder.ForTag(PlatformMetrics.HttpRequestCountName, "route", template);
        Assert.Single(counts);
        Assert.Equal(204, counts[0].Tags["status_code"]);
        Assert.Empty(recorder.ForTag(PlatformMetrics.HttpRequestErrorsName, "route", template));
    }

    [Fact]
    public async Task Middleware_RecordsError_WhenDownstreamThrows()
    {
        var template = $"api/v1/boom/{Guid.NewGuid():N}";
        using var recorder = new MetricRecorder();
        using var metrics = new PlatformMetrics();

        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.SetEndpoint(new RouteEndpoint(
            _ => Task.CompletedTask,
            RoutePatternFactory.Parse(template),
            order: 0,
            new EndpointMetadataCollection(),
            displayName: "test"));

        var middleware = new HttpMetricsMiddleware(
            next: _ => throw new InvalidOperationException("boom"),
            metrics);

        await Assert.ThrowsAsync<InvalidOperationException>(() => middleware.InvokeAsync(context));

        Assert.Single(recorder.ForTag(PlatformMetrics.HttpRequestCountName, "route", template));
        Assert.Single(recorder.ForTag(PlatformMetrics.HttpRequestErrorsName, "route", template));
    }
}
