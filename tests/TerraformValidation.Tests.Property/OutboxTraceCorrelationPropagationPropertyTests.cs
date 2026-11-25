using System.Diagnostics;
using FsCheck;
using FsCheck.Fluent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Workers;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 24: Trace/correlation propagation across the outbox
///
/// For any originating producer context — with or without an ambient <see cref="Activity"/>, with or
/// without an ambient <c>Correlation_Id</c>, and with or without caller-supplied values that must
/// win over the ambient ones — enqueueing a message through <see cref="OutboxWriter"/> and then
/// draining it through <see cref="OutboxDrainBackgroundService.DrainOnceAsync"/> preserves the
/// linkage end-to-end:
///
/// <list type="bullet">
///   <item>the handler observes <see cref="CorrelationContext.Current"/> equal to the
///   <c>Correlation_Id</c> persisted on the outbox record (Requirement 3.4);</item>
///   <item>when the persisted <c>traceparent</c> is usable, the drain span's <c>TraceId</c> and
///   <c>ParentSpanId</c> equal the trace/span ids it encodes — which, when the producer had an
///   ambient activity and supplied no trace context, are the producer's own
///   (Requirement 1.3);</item>
///   <item>when there was no ambient activity and no usable persisted <c>traceparent</c>, the drain
///   span is unparented and delivery still succeeds (graceful degradation).</item>
/// </list>
///
/// Components under test: <see cref="OutboxWriter"/> (ambient capture), <see cref="OutboxDrainer"/>
/// (persistence round-trip) and <see cref="OutboxDrainBackgroundService"/> (correlation scope +
/// span parenting), over a real EF Core context (InMemory provider) with a second context standing
/// in for the worker's own DI scope. An <see cref="ActivityListener"/> is registered because
/// <see cref="ActivitySource.StartActivity(string, ActivityKind)"/> returns <c>null</c> when nothing
/// is listening, so span parentage is unobservable without one.
///
/// Validates: Requirements 1.3, 3.4
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
public class OutboxTraceCorrelationPropagationPropertyTests
{
    private const string EventType = "run.applied";

    /// <summary>How a caller-supplied <c>traceparent</c> was produced, for counterexample labels.</summary>
    private enum TraceParentKind
    {
        /// <summary>No caller-supplied value: the writer must capture the ambient one (if any).</summary>
        Absent,

        /// <summary>A well-formed W3C traceparent supplied by the caller; it must win over ambient.</summary>
        Valid,

        /// <summary>An unparseable value: the drain span must be unparented, not a failure.</summary>
        Malformed,
    }

    private sealed record TraceParentCandidate(string? Value, TraceParentKind Kind);

    private sealed record Scenario(
        bool HasAmbientActivity,
        string? AmbientCorrelationId,
        string? SuppliedCorrelationId,
        TraceParentCandidate SuppliedTraceContext);

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 24")]
    public FsCheck.Property EnqueueThenDrain_PreservesCorrelationId_AndLinksDrainSpanToOriginatingTrace()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var previousActivity = Activity.Current;
            Activity.Current = null;

            using var capture = new SpanCapture(ObservabilityRegistration.ActivitySourceName);
            try
            {
                var databaseName = $"outbox-trace-{Guid.NewGuid():N}";

                // ---------------------------------------------------------------------------
                // Producer side: enqueue inside the ambient context of the "request".
                // ---------------------------------------------------------------------------
                OutboxMessage enqueued;
                string? producerTraceParent = null;
                ActivityTraceId producerTraceId = default;
                ActivitySpanId producerSpanId = default;

                using (var producerDb = NewDb(databaseName))
                using (CorrelationContext.BeginScope(scenario.AmbientCorrelationId))
                {
                    var producer = scenario.HasAmbientActivity
                        ? PlatformTracing.Source.StartActivity("producer", ActivityKind.Server)
                        : null;

                    try
                    {
                        if (scenario.HasAmbientActivity)
                        {
                            // The listener guarantees creation; without it there is nothing to propagate.
                            Assert.NotNull(producer);
                            producerTraceParent = producer!.Id;
                            producerTraceId = producer.TraceId;
                            producerSpanId = producer.SpanId;
                        }

                        enqueued = OutboxMessage.For(
                            Guid.NewGuid(),
                            EventType,
                            new { value = 1 },
                            correlationId: scenario.SuppliedCorrelationId,
                            traceContext: scenario.SuppliedTraceContext.Value);

                        new OutboxWriter(producerDb).Enqueue(enqueued);
                        producerDb.SaveChanges();
                    }
                    finally
                    {
                        producer?.Stop();
                        producer?.Dispose();
                    }
                }

                // Leave the producer execution context entirely: from here the only path back to the
                // originating correlation id and trace is what was persisted on the row.
                Activity.Current = null;
                Assert.Null(CorrelationContext.Current);

                // Caller-supplied values win over ambient ones; a blank supplied value is treated as
                // absent, so the ambient value (if any) is captured instead.
                var expectedCorrelationId = Blank(scenario.SuppliedCorrelationId)
                    ? (Blank(scenario.AmbientCorrelationId) ? null : scenario.AmbientCorrelationId)
                    : scenario.SuppliedCorrelationId;

                var expectedTraceContext = Blank(scenario.SuppliedTraceContext.Value)
                    ? producerTraceParent
                    : scenario.SuppliedTraceContext.Value;

                // ---------------------------------------------------------------------------
                // Consumer side: a fresh context, standing in for the worker's own DI scope.
                // ---------------------------------------------------------------------------
                using var drainDb = NewDb(databaseName);

                var persisted = drainDb.OutboxMessages.Single(m => m.Id == enqueued.Id);
                Assert.Equal(expectedCorrelationId, persisted.CorrelationId);
                Assert.Equal(expectedTraceContext, persisted.TraceContext);

                var handler = new RecordingHandler(EventType);
                NewWorker()
                    .DrainOnceAsync(new OutboxDrainer(drainDb), [handler], CancellationToken.None)
                    .GetAwaiter().GetResult();

                // Propagation is a pure add-on: the message is delivered either way.
                Assert.Equal([enqueued.Id], handler.Handled);
                Assert.Equal(
                    OutboxMessage.StatusDelivered,
                    drainDb.OutboxMessages.Single(m => m.Id == enqueued.Id).Status);

                // Requirement 3.4: the handler runs under the record's originating Correlation_Id,
                // and the scope is released afterwards so nothing leaks to the next message.
                var observedCorrelationId = Assert.Single(handler.ObservedCorrelationIds);
                Assert.Equal(persisted.CorrelationId, observedCorrelationId);
                Assert.Null(CorrelationContext.Current);

                var span = Assert.Single(handler.ObservedActivities);
                Assert.NotNull(span);
                Assert.Equal(ActivityKind.Consumer, span!.Kind);
                Assert.StartsWith(OutboxDrainBackgroundService.ActivityName, span.OperationName);

                var parentable = PlatformTracing.TryParseTraceParent(persisted.TraceContext, out var parent);
                if (parentable)
                {
                    // Requirement 1.3: the drain span joins the originating trace as a child of the
                    // span that enqueued the message.
                    Assert.Equal(parent.TraceId, span.TraceId);
                    Assert.Equal(parent.SpanId, span.ParentSpanId);

                    if (scenario.HasAmbientActivity && Blank(scenario.SuppliedTraceContext.Value))
                    {
                        Assert.Equal(producerTraceId, span.TraceId);
                        Assert.Equal(producerSpanId, span.ParentSpanId);
                    }
                }
                else
                {
                    // Graceful degradation: no ambient activity, or an unusable persisted value.
                    Assert.Equal(default, span.ParentSpanId);
                    Assert.NotEqual(default, span.TraceId);
                }

                if (!Blank(persisted.CorrelationId))
                {
                    Assert.Equal(
                        persisted.CorrelationId,
                        span.GetTagItem(CorrelationContext.LogPropertyName));
                }

                return true.ToProperty()
                    .Label(
                        $"ambientActivity={scenario.HasAmbientActivity} " +
                        $"ambientCorrelation={Describe(scenario.AmbientCorrelationId)} " +
                        $"suppliedCorrelation={Describe(scenario.SuppliedCorrelationId)} " +
                        $"suppliedTraceParent={scenario.SuppliedTraceContext.Kind}:{Describe(scenario.SuppliedTraceContext.Value)} " +
                        $"persistedCorrelation={Describe(persisted.CorrelationId)} " +
                        $"persistedTraceParent={Describe(persisted.TraceContext)} " +
                        $"parented={parentable}")
                    .Classify(parentable, "drain span joins originating trace")
                    .Classify(!parentable, "drain span unparented (degraded)")
                    .Classify(!Blank(scenario.SuppliedCorrelationId), "caller-supplied correlation id wins")
                    .Classify(scenario.SuppliedTraceContext.Kind == TraceParentKind.Malformed, "malformed traceparent");
            }
            finally
            {
                Activity.Current = previousActivity;
            }
        });
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private static Gen<Scenario> ScenarioGen() =>
        from hasAmbientActivity in ArbMap.Default.GeneratorFor<bool>()
        from ambientCorrelationId in CorrelationIdGen()
        from suppliedCorrelationId in CorrelationIdGen()
        from suppliedTraceContext in TraceParentGen()
        select new Scenario(hasAmbientActivity, ambientCorrelationId, suppliedCorrelationId, suppliedTraceContext);

    /// <summary>
    /// Correlation identifiers a producer may hold or supply, including the absent/blank forms that
    /// must be treated as "not supplied". Values are already trimmed, matching what
    /// <see cref="CorrelationContext.BeginScope"/> establishes and what a caller that reuses a run's
    /// correlation id would pass.
    /// </summary>
    private static Gen<string?> CorrelationIdGen() =>
        Gen.Frequency(
            (2, Gen.Constant<string?>(null)),
            (1, Gen.Elements<string?>("", " ", "\t", "   ")),
            (3, Gen.Elements<string?>(
                "corr-from-producer",
                "run-42",
                "A.B_C-D:E",
                "request_1234567890")),
            (3, GeneratedIdGen().Select(id => (string?)id)));

    private static Gen<string> GeneratedIdGen() =>
        Gen.Choose(1, 64).SelectMany(length =>
            Gen.ArrayOf(
                Gen.Elements("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_.:".ToCharArray()),
                length)
            .Select(chars => new string(chars)));

    /// <summary>
    /// Caller-supplied trace contexts: absent (so the writer must capture the ambient traceparent),
    /// a well-formed W3C traceparent that must win over the ambient one, and unparseable values that
    /// must degrade to an unparented drain span rather than failing delivery.
    /// </summary>
    private static Gen<TraceParentCandidate> TraceParentGen() =>
        Gen.Frequency(
            (4, Gen.Constant(new TraceParentCandidate(null, TraceParentKind.Absent))),
            (1, Gen.Elements("", " ", "  ").Select(v => new TraceParentCandidate(v, TraceParentKind.Absent))),
            (3, ValidTraceParentGen().Select(v => new TraceParentCandidate(v, TraceParentKind.Valid))),
            (2, MalformedTraceParentGen().Select(v => new TraceParentCandidate(v, TraceParentKind.Malformed))));

    /// <summary>
    /// A well-formed <c>00-{32 hex}-{16 hex}-{flags}</c> traceparent. Bytes are generated non-zero so
    /// neither the trace id nor the span id is the all-zero (invalid) value.
    /// </summary>
    private static Gen<string> ValidTraceParentGen() =>
        from traceIdBytes in Gen.ArrayOf(Gen.Choose(1, 255), 16)
        from spanIdBytes in Gen.ArrayOf(Gen.Choose(1, 255), 8)
        from flags in Gen.Elements("00", "01")
        select $"00-{Hex(traceIdBytes)}-{Hex(spanIdBytes)}-{flags}";

    /// <summary>Values that cannot be parsed as a W3C traceparent.</summary>
    private static Gen<string> MalformedTraceParentGen() =>
        Gen.Frequency(
            (3, Gen.Elements(
                "not-a-traceparent",
                "00",
                "00-",
                "00-abc-def-01",
                "zz-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
                "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7",
                "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-0",
                "00-00000000000000000000000000000000-00f067aa0ba902b7-01",
                "00-4bf92f3577b34da6a3ce929d0e0e4736-0000000000000000-01",
                "{\"traceparent\":\"00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01\"}")),
            // A structurally correct traceparent whose hex is corrupted by a non-hex character.
            (2, from traceIdBytes in Gen.ArrayOf(Gen.Choose(1, 255), 16)
                from spanIdBytes in Gen.ArrayOf(Gen.Choose(1, 255), 8)
                from index in Gen.Choose(0, 31)
                from bad in Gen.Elements('g', 'x', 'z', '-', ' ', '!')
                let traceId = ReplaceAt(Hex(traceIdBytes), index, bad)
                select $"00-{traceId}-{Hex(spanIdBytes)}-01"));

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    private static PlatformDbContext NewDb(string databaseName) =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options);

    private static OutboxDrainBackgroundService NewWorker() =>
        new(new UnusedScopeFactory(), NullLogger<OutboxDrainBackgroundService>.Instance);

    private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);

    private static string Hex(int[] bytes) =>
        string.Concat(bytes.Select(b => (b & 0xFF).ToString("x2")));

    private static string ReplaceAt(string value, int index, char replacement)
    {
        var chars = value.ToCharArray();
        chars[index] = replacement;
        return new string(chars);
    }

    private static string Describe(string? value) => value switch
    {
        null => "<null>",
        "" => "<empty>",
        _ when string.IsNullOrWhiteSpace(value) => $"<whitespace:{value.Length}>",
        _ => value.Length <= 40 ? value : value[..40] + "…",
    };

    /// <summary>
    /// Records the ambient correlation id and activity observed at handling time — the two things the
    /// consumer must see for the linkage to hold.
    /// </summary>
    private sealed class RecordingHandler : IOutboxMessageHandler
    {
        public RecordingHandler(string eventType) => EventType = eventType;

        public string EventType { get; }
        public List<Guid> Handled { get; } = [];
        public List<string?> ObservedCorrelationIds { get; } = [];
        public List<Activity?> ObservedActivities { get; } = [];

        public Task HandleAsync(OutboxMessage message, CancellationToken ct)
        {
            ObservedCorrelationIds.Add(CorrelationContext.Current);
            ObservedActivities.Add(Activity.Current);
            Handled.Add(message.Id);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Registers an <see cref="ActivityListener"/> for one source so the drain span is actually
    /// created (production code treats a null activity as "untraced and carry on").
    /// </summary>
    private sealed class SpanCapture : IDisposable
    {
        private readonly ActivityListener _listener;

        public SpanCapture(string sourceName)
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == sourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            };

            ActivitySource.AddActivityListener(_listener);
        }

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>Never used: <c>DrainOnceAsync</c> receives its dependencies directly.</summary>
    private sealed class UnusedScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new NotSupportedException();
    }
}
