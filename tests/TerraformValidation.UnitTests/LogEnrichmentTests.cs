using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using TerraformValidation.Api.Middleware;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Covers structured-log enrichment (Requirements 3.1, 3.2, 3.3): the Serilog enrichers attach
/// <c>Correlation_Id</c> and <c>Trace_Id</c> to every log event, and the correlation middleware
/// assigns or propagates the <c>Correlation_Id</c> for the request scope.
///
/// Log events are captured with an in-memory sink so assertions inspect the actual
/// <see cref="LogEvent"/> properties rather than formatted output.
/// </summary>
public class LogEnrichmentTests
{
    /// <summary>In-memory sink capturing emitted log events.</summary>
    private sealed class CollectingSink : ILogEventSink
    {
        private readonly List<LogEvent> _events = new();
        private readonly object _gate = new();

        public void Emit(LogEvent logEvent)
        {
            lock (_gate)
            {
                _events.Add(logEvent);
            }
        }

        public IReadOnlyList<LogEvent> Events
        {
            get
            {
                lock (_gate)
                {
                    return _events.ToList();
                }
            }
        }

        public LogEvent Single()
        {
            var events = Events;
            Assert.Single(events);
            return events[0];
        }
    }

    private static (Logger Logger, CollectingSink Sink) BuildLogger(
        IHttpContextAccessor? httpContextAccessor = null)
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Enrich.With(new CorrelationIdEnricher(httpContextAccessor))
            .Enrich.With(new TraceIdEnricher())
            .WriteTo.Sink(sink)
            .CreateLogger();

        return (logger, sink);
    }

    private static string? Property(LogEvent logEvent, string name)
        => logEvent.Properties.TryGetValue(name, out var value)
            ? (value as ScalarValue)?.Value?.ToString()
            : null;

    [Fact]
    public void EnrichesCorrelationIdFromAmbientScope()
    {
        var (logger, sink) = BuildLogger();
        using var _ = logger;

        using (CorrelationContext.BeginScope("req-abc-123"))
        {
            logger.Information("hello");
        }

        Assert.Equal("req-abc-123", Property(sink.Single(), CorrelationContext.LogPropertyName));
    }

    [Fact]
    public void EnrichesCorrelationIdFromHttpContextItemsWhenNoAmbientScope()
    {
        var context = new DefaultHttpContext();
        context.Items[CorrelationContext.HttpContextItemKey] = "from-http-context";
        var accessor = new HttpContextAccessor { HttpContext = context };

        var (logger, sink) = BuildLogger(accessor);
        using var _ = logger;

        logger.Information("hello");

        Assert.Equal("from-http-context", Property(sink.Single(), CorrelationContext.LogPropertyName));
    }

    [Fact]
    public void EnrichesTraceIdFromCurrentActivity()
    {
        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            var (logger, sink) = BuildLogger();
            using var _ = logger;

            using var activity = new Activity("unit-of-work").Start();
            logger.Information("hello");

            Assert.Equal(activity.TraceId.ToHexString(), Property(sink.Single(), TraceIdEnricher.LogPropertyName));
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    [Fact]
    public void OmitsPropertiesWhenNoCorrelationOrTraceExists()
    {
        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            var (logger, sink) = BuildLogger();
            using var _ = logger;

            logger.Information("hello");

            var logEvent = sink.Single();
            Assert.False(logEvent.Properties.ContainsKey(CorrelationContext.LogPropertyName));
            Assert.False(logEvent.Properties.ContainsKey(TraceIdEnricher.LogPropertyName));
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    [Fact]
    public async Task EnrichesEventsEmittedOutsideRequestScopeByWorkerCode()
    {
        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            var (logger, sink) = BuildLogger();
            using var _ = logger;

            // A worker adopting an originating Correlation_Id, logging from an async continuation
            // with no HttpContext and no Serilog LogContext push at all.
            using (CorrelationContext.BeginScope("worker-corr-1"))
            using (var activity = new Activity("outbox.drain").Start())
            {
                await Task.Run(() => logger.Information("processed"));

                var logEvent = sink.Single();
                Assert.Equal("worker-corr-1", Property(logEvent, CorrelationContext.LogPropertyName));
                Assert.Equal(activity.TraceId.ToHexString(), Property(logEvent, TraceIdEnricher.LogPropertyName));
            }
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    [Fact]
    public void AmbientScopeRestoresPreviousValueOnDispose()
    {
        using (CorrelationContext.BeginScope("outer"))
        {
            using (CorrelationContext.BeginScope("inner"))
            {
                Assert.Equal("inner", CorrelationContext.Current);
            }

            Assert.Equal("outer", CorrelationContext.Current);
        }

        Assert.Null(CorrelationContext.Current);
    }

    [Fact]
    public async Task MiddlewareAssignsCorrelationIdWhenInboundHeaderIsMissing()
    {
        var (logger, sink) = BuildLogger();
        using var _ = logger;

        var context = new DefaultHttpContext();
        var middleware = new CorrelationIdMiddleware(_ =>
        {
            logger.Information("handling");
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        var assigned = Assert.IsType<string>(context.Items[CorrelationContext.HttpContextItemKey]);
        Assert.False(string.IsNullOrWhiteSpace(assigned));
        Assert.Equal(assigned, context.Response.Headers[CorrelationContext.HeaderName].ToString());
        Assert.Equal(assigned, Property(sink.Single(), CorrelationContext.LogPropertyName));

        // Scope is released once the request completes.
        Assert.Null(CorrelationContext.Current);
    }

    [Fact]
    public async Task MiddlewarePropagatesInboundCorrelationId()
    {
        var (logger, sink) = BuildLogger();
        using var _ = logger;

        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationContext.HeaderName] = "caller-supplied-42";

        var middleware = new CorrelationIdMiddleware(_ =>
        {
            logger.Information("handling");
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.Equal("caller-supplied-42", context.Items[CorrelationContext.HttpContextItemKey]);
        Assert.Equal("caller-supplied-42", context.Response.Headers[CorrelationContext.HeaderName].ToString());
        Assert.Equal("caller-supplied-42", Property(sink.Single(), CorrelationContext.LogPropertyName));
    }

    [Theory]
    [InlineData("has spaces")]
    [InlineData("newline\ninjected")]
    [InlineData("")]
    public async Task MiddlewareReplacesUnusableInboundCorrelationId(string inbound)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationContext.HeaderName] = inbound;

        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask);
        await middleware.InvokeAsync(context);

        var assigned = Assert.IsType<string>(context.Items[CorrelationContext.HttpContextItemKey]);
        Assert.NotEqual(inbound, assigned);
        Assert.True(Guid.TryParse(assigned, out _));
    }
}
