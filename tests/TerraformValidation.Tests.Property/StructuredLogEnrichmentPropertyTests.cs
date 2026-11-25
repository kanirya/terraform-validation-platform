using System.Diagnostics;
using FsCheck;
using FsCheck.Fluent;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 25: Structured-log correlation and trace enrichment
///
/// For any request scope, every log entry emitted while handling the request carries the single
/// assigned <c>Correlation_Id</c>, and when an <see cref="Activity"/> is present each related entry
/// includes its <c>Trace_Id</c> (and omits the field when no trace exists).
///
/// Components under test: <see cref="CorrelationIdEnricher"/> and <see cref="TraceIdEnricher"/> over
/// <see cref="CorrelationContext"/>. Correlation candidates cover both identifiers the middleware
/// accepts and values <see cref="CorrelationContext.Sanitize"/> must reject (which the middleware
/// replaces with a freshly assigned identifier, so a hostile inbound header never reaches the log
/// stream). Log events are captured with an in-memory <see cref="ILogEventSink"/> so assertions
/// inspect real <see cref="LogEvent"/> properties rather than formatted output.
///
/// Validates: Requirements 3.2, 3.3
/// </summary>
public class StructuredLogEnrichmentPropertyTests
{
    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 25")]
    public FsCheck.Property EveryEventInScopeCarriesCorrelationId_AndTraceIdWhenAnActivityExists()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var (candidate, correlationEstablished, hasActivity, eventCount) = scenario;

            // Model the correlation middleware: an inbound identifier is used only when it survives
            // sanitization, otherwise a fresh identifier is assigned. When no correlation is
            // established at all, the ambient value stays absent.
            var accepted = CorrelationContext.Sanitize(candidate);
            var expectedCorrelationId = correlationEstablished
                ? accepted ?? CorrelationContext.NewId()
                : null;

            var previousActivity = Activity.Current;
            Activity.Current = null;
            try
            {
                var (logger, sink) = BuildLogger();
                using var _ = logger;

                string? expectedTraceId;
                using (CorrelationContext.BeginScope(expectedCorrelationId))
                {
                    var activity = hasActivity ? new Activity("unit-of-work").Start() : null;
                    try
                    {
                        expectedTraceId = activity?.TraceId.ToHexString();

                        for (var i = 0; i < eventCount; i++)
                        {
                            logger.Information("event {Index}", i);
                        }
                    }
                    finally
                    {
                        activity?.Dispose();
                    }
                }

                var events = sink.Events;
                Assert.Equal(eventCount, events.Count);

                foreach (var logEvent in events)
                {
                    // Requirement 3.2: every entry emitted in the scope carries the single
                    // established Correlation_Id, and the property is absent when none exists.
                    Assert.Equal(
                        expectedCorrelationId,
                        Property(logEvent, CorrelationContext.LogPropertyName));

                    // Requirement 3.3: Trace_Id mirrors Activity.Current, and is omitted entirely
                    // when no trace exists (never an all-zero placeholder).
                    Assert.Equal(
                        expectedTraceId,
                        Property(logEvent, TraceIdEnricher.LogPropertyName));

                    if (expectedCorrelationId is null)
                    {
                        Assert.False(logEvent.Properties.ContainsKey(CorrelationContext.LogPropertyName));
                    }

                    if (expectedTraceId is null)
                    {
                        Assert.False(logEvent.Properties.ContainsKey(TraceIdEnricher.LogPropertyName));
                    }

                    // A candidate rejected by Sanitize never appears in the log stream.
                    if (correlationEstablished && accepted is null && candidate is not null)
                    {
                        Assert.NotEqual(
                            candidate,
                            Property(logEvent, CorrelationContext.LogPropertyName));
                    }
                }

                // The ambient scope is released, so nothing leaks to the next logical operation.
                Assert.Null(CorrelationContext.Current);

                return true.ToProperty().Label(
                    $"established={correlationEstablished}, accepted={accepted is not null}, " +
                    $"activity={hasActivity}, events={eventCount}");
            }
            finally
            {
                Activity.Current = previousActivity;
            }
        });
    }

    // ---------------------------------------------------------------------------------------
    // Logger + sink
    // ---------------------------------------------------------------------------------------

    /// <summary>In-memory sink capturing emitted log events for inspection.</summary>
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
    }

    /// <summary>
    /// A logger carrying only the two enrichers under test. No <c>IHttpContextAccessor</c> is
    /// supplied, so enrichment must come from the ambient correlation scope and
    /// <see cref="Activity.Current"/> alone.
    /// </summary>
    private static (Logger Logger, CollectingSink Sink) BuildLogger()
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Enrich.With(new CorrelationIdEnricher(null))
            .Enrich.With(new TraceIdEnricher())
            .WriteTo.Sink(sink)
            .CreateLogger();

        return (logger, sink);
    }

    private static string? Property(LogEvent logEvent, string name)
        => logEvent.Properties.TryGetValue(name, out var value)
            ? (value as ScalarValue)?.Value?.ToString()
            : null;

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private static Gen<(string? Candidate, bool CorrelationEstablished, bool HasActivity, int EventCount)>
        ScenarioGen() =>
        CandidateGen().SelectMany(candidate =>
            Gen.Choose(0, 1).SelectMany(established =>
                Gen.Choose(0, 1).SelectMany(activity =>
                    Gen.Choose(1, 5).Select(eventCount =>
                        (candidate, established == 1, activity == 1, eventCount)))));

    /// <summary>
    /// Inbound correlation candidates: identifiers <see cref="CorrelationContext.Sanitize"/> accepts,
    /// and values it must reject (disallowed characters, over-length, blank).
    /// </summary>
    private static Gen<string?> CandidateGen() =>
        Gen.Choose(0, 3).SelectMany(bucket => bucket switch
        {
            0 => ValidIdGen().Select(id => (string?)id),
            1 => Gen.Elements<string?>(
                Guid.NewGuid().ToString("D"),
                "req-abc-123",
                "caller-supplied-42",
                "A.B_C-D:E",
                new string('c', 128)),
            2 => OverLongIdGen().Select(id => (string?)id),
            _ => RejectedIdGen().Select(id => (string?)id),
        });

    /// <summary>Identifiers within the accepted character set and length bound.</summary>
    private static Gen<string> ValidIdGen() =>
        Gen.Choose(1, 128).SelectMany(length =>
            Gen.ListOf(AllowedCharGen(), length).Select(chars => new string(chars.ToArray())));

    private static Gen<char> AllowedCharGen() =>
        Gen.Elements("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_.:".ToCharArray());

    /// <summary>Identifiers that use only allowed characters but exceed the 128-character bound.</summary>
    private static Gen<string> OverLongIdGen() =>
        Gen.Choose(129, 400).SelectMany(length =>
            Gen.ListOf(AllowedCharGen(), length).Select(chars => new string(chars.ToArray())));

    /// <summary>
    /// Candidates Sanitize must reject: control characters, whitespace, punctuation outside the
    /// allowed set, non-ASCII text, and blank values.
    /// </summary>
    private static Gen<string> RejectedIdGen() =>
        Gen.Choose(0, 1).SelectMany(bucket => bucket == 0
            ? Gen.Elements(
                "has spaces",
                "newline\ninjected",
                "carriage\rreturn",
                "tab\tseparated",
                "\u001b[31mansi",
                "\0embedded-null",
                "path/traversal",
                "back\\slash",
                "semi;colon",
                "comma,separated",
                "quote\"mark",
                "brace{}",
                "unicode-ünïcødé",
                "emoji-🔐",
                "   ",
                string.Empty)
            : ValidIdGen().SelectMany(baseId =>
                DisallowedCharGen().SelectMany(bad =>
                    Gen.Choose(0, baseId.Length).Select(index => baseId.Insert(index, bad.ToString())))));

    private static Gen<char> DisallowedCharGen() =>
        Gen.Elements(" \t\r\n/\\;,\"'#%&()=+*@!$^|<>?{}[]~`".ToCharArray());
}
