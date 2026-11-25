using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Tests.Unit.Observability;
using TerraformValidation.Workers;

namespace TerraformValidation.Tests.Unit.Workers;

/// <summary>
/// Unit tests for the outbox drain worker's dispatch pass (Requirements 6.3, 6.4): each claimed
/// message goes to the handler matching its event type, success marks delivered, a handler
/// exception applies the failure policy, and a message with no usable handler is failed (so it
/// backs off and eventually dead-letters) rather than being re-claimed forever.
/// </summary>
public class OutboxDrainBackgroundServiceTests
{
    private static OutboxDrainBackgroundService NewWorker() =>
        new(new ThrowingScopeFactory(), NullLogger<OutboxDrainBackgroundService>.Instance);

    private static OutboxMessage NewMessage(string eventType) =>
        OutboxMessage.For(Guid.NewGuid(), eventType, new { value = 1 });

    [Fact]
    public async Task DrainOnce_DispatchesToMatchingHandler_AndMarksDelivered()
    {
        var message = NewMessage("run.applied");
        var drainer = new FakeDrainer(message);
        var target = new FakeHandler("run.applied");
        var other = new FakeHandler("audit.entry");

        await NewWorker().DrainOnceAsync(drainer, [other, target], CancellationToken.None);

        Assert.Equal([message.Id], target.Handled);
        Assert.Empty(other.Handled);
        Assert.Equal([message.Id], drainer.Delivered);
        Assert.Empty(drainer.Failures);
    }

    [Fact]
    public async Task DrainOnce_AppliesFailure_WhenHandlerThrows()
    {
        var message = NewMessage("run.applied");
        var drainer = new FakeDrainer(message);
        var handler = new FakeHandler("run.applied") { Throw = new InvalidOperationException("boom") };

        await NewWorker().DrainOnceAsync(drainer, [handler], CancellationToken.None);

        Assert.Empty(drainer.Delivered);
        var (id, error) = Assert.Single(drainer.Failures);
        Assert.Equal(message.Id, id);
        Assert.Equal("boom", error);
    }

    [Fact]
    public async Task DrainOnce_AppliesFailure_WhenNoHandlerMatches()
    {
        var message = NewMessage("unknown.event");
        var drainer = new FakeDrainer(message);

        await NewWorker().DrainOnceAsync(drainer, [new FakeHandler("run.applied")], CancellationToken.None);

        Assert.Empty(drainer.Delivered);
        var (id, error) = Assert.Single(drainer.Failures);
        Assert.Equal(message.Id, id);
        Assert.Contains("unknown.event", error);
    }

    [Fact]
    public async Task DrainOnce_AppliesFailure_WhenDispatchIsAmbiguous()
    {
        var message = NewMessage("run.applied");
        var drainer = new FakeDrainer(message);

        await NewWorker().DrainOnceAsync(
            drainer,
            [new FakeHandler("run.applied"), new FakeHandler("run.applied")],
            CancellationToken.None);

        Assert.Empty(drainer.Delivered);
        Assert.Single(drainer.Failures);
    }

    [Fact]
    public async Task DrainOnce_ContinuesWithRemainingMessages_AfterAFailure()
    {
        var failing = NewMessage("run.applied");
        var succeeding = NewMessage("audit.entry");
        var drainer = new FakeDrainer(failing, succeeding);
        var badHandler = new FakeHandler("run.applied") { Throw = new InvalidOperationException("boom") };
        var goodHandler = new FakeHandler("audit.entry");

        await NewWorker().DrainOnceAsync(drainer, [badHandler, goodHandler], CancellationToken.None);

        Assert.Equal([succeeding.Id], drainer.Delivered);
        Assert.Equal([failing.Id], drainer.Failures.Select(f => f.Id).ToList());
        Assert.Equal([succeeding.Id], goodHandler.Handled);
    }

    [Fact]
    public async Task DrainOnce_IsANoOp_WhenNothingIsPending()
    {
        var drainer = new FakeDrainer();

        await NewWorker().DrainOnceAsync(drainer, [new FakeHandler("run.applied")], CancellationToken.None);

        Assert.Empty(drainer.Delivered);
        Assert.Empty(drainer.Failures);
    }

    // ---------------------------------------------------------------------------------------
    // Trace / correlation propagation across the outbox (Requirements 1.3, 3.4)
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task DrainOnce_AdoptsRecordCorrelationId_WhileHandlingTheMessage()
    {
        var message = OutboxMessage.For(
            Guid.NewGuid(), "run.applied", new { value = 1 }, correlationId: "corr-from-producer");
        var drainer = new FakeDrainer(message);
        var handler = new FakeHandler("run.applied");

        await NewWorker().DrainOnceAsync(drainer, [handler], CancellationToken.None);

        // Requirement 3.4: consumer log entries carry the originating correlation id.
        Assert.Equal(["corr-from-producer"], handler.ObservedCorrelationIds);
        // The scope is disposed per message, so nothing leaks past the pass.
        Assert.Null(CorrelationContext.Current);
    }

    [Fact]
    public async Task DrainOnce_JoinsOriginatingTrace_WhenRecordCarriesTraceParent()
    {
        using var capture = new ActivityCapture(ObservabilityRegistration.ActivitySourceName);

        // Produce a traceparent the way an enqueueing request would, then leave that execution
        // context entirely so the only path back to the trace is the persisted value.
        var producer = PlatformTracing.Source.StartActivity("producer");
        Assert.NotNull(producer);
        var traceParent = producer!.Id;
        var producerTraceId = producer.TraceId;
        var producerSpanId = producer.SpanId;
        producer.Stop();
        Activity.Current = null;

        var message = OutboxMessage.For(
            Guid.NewGuid(), "run.applied", new { value = 1 }, traceContext: traceParent);
        var drainer = new FakeDrainer(message);
        var handler = new FakeHandler("run.applied");

        await NewWorker().DrainOnceAsync(drainer, [handler], CancellationToken.None);

        var observed = Assert.Single(handler.ObservedActivities);
        Assert.NotNull(observed);
        // Requirement 1.3: the drain span is part of the originating trace, parented to the
        // span that enqueued the message.
        Assert.Equal(producerTraceId, observed!.TraceId);
        Assert.Equal(producerSpanId, observed.ParentSpanId);
        Assert.Equal(ActivityKind.Consumer, observed.Kind);
        Assert.Equal([message.Id], drainer.Delivered);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-traceparent")]
    public async Task DrainOnce_StartsUnparentedSpan_WhenTraceParentIsMissingOrMalformed(string? traceContext)
    {
        using var capture = new ActivityCapture(ObservabilityRegistration.ActivitySourceName);
        Activity.Current = null;

        var message = OutboxMessage.For(
            Guid.NewGuid(), "run.applied", new { value = 1 }, traceContext: traceContext);
        var drainer = new FakeDrainer(message);
        var handler = new FakeHandler("run.applied");

        await NewWorker().DrainOnceAsync(drainer, [handler], CancellationToken.None);

        var observed = Assert.Single(handler.ObservedActivities);
        Assert.NotNull(observed);
        Assert.Equal(default, observed!.ParentSpanId);
        Assert.NotEqual(default, observed.TraceId);
        // Degradation only: delivery still succeeds.
        Assert.Equal([message.Id], drainer.Delivered);
        Assert.Empty(drainer.Failures);
    }

    [Fact]
    public async Task DrainOnce_TagsDrainSpan_AndMarksItFailedWhenTheHandlerThrows()
    {
        using var capture = new ActivityCapture(ObservabilityRegistration.ActivitySourceName);
        Activity.Current = null;

        var message = OutboxMessage.For(
            Guid.NewGuid(), "run.applied", new { value = 1 }, correlationId: "corr-1");
        var drainer = new FakeDrainer(message);
        var handler = new FakeHandler("run.applied") { Throw = new InvalidOperationException("boom") };

        await NewWorker().DrainOnceAsync(drainer, [handler], CancellationToken.None);

        var span = capture.SingleOrDefault(a =>
            Equals(a.GetTagItem("messaging.message.id"), message.Id));
        Assert.NotNull(span);
        Assert.Equal("run.applied", span!.GetTagItem("outbox.event_type"));
        Assert.Equal("corr-1", span.GetTagItem(CorrelationContext.LogPropertyName));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Single(drainer.Failures);
    }

    private sealed class FakeDrainer : IOutboxDrainer
    {
        private readonly List<OutboxMessage> _pending;

        public FakeDrainer(params OutboxMessage[] pending) => _pending = [.. pending];

        public List<Guid> Delivered { get; } = [];
        public List<(Guid Id, string? Error)> Failures { get; } = [];

        public Task<IReadOnlyList<OutboxMessage>> ClaimPendingAsync(int batchSize, DateTime now, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<OutboxMessage>>(_pending.Take(batchSize).ToList());

        public Task MarkDeliveredAsync(Guid outboxId, DateTime now, CancellationToken ct)
        {
            Delivered.Add(outboxId);
            return Task.CompletedTask;
        }

        public Task<bool> ApplyFailureAsync(Guid outboxId, string? error, DateTime now, CancellationToken ct)
        {
            Failures.Add((outboxId, error));
            return Task.FromResult(false);
        }
    }

    private sealed class FakeHandler : IOutboxMessageHandler
    {
        public FakeHandler(string eventType) => EventType = eventType;

        public string EventType { get; }
        public Exception? Throw { get; init; }
        public List<Guid> Handled { get; } = [];

        /// <summary>Ambient correlation id observed at handling time (Requirement 3.4).</summary>
        public List<string?> ObservedCorrelationIds { get; } = [];

        /// <summary>Ambient activity observed at handling time (Requirement 1.3).</summary>
        public List<Activity?> ObservedActivities { get; } = [];

        public Task HandleAsync(OutboxMessage message, CancellationToken ct)
        {
            ObservedCorrelationIds.Add(CorrelationContext.Current);
            ObservedActivities.Add(Activity.Current);

            if (Throw is not null) throw Throw;
            Handled.Add(message.Id);
            return Task.CompletedTask;
        }
    }

    /// <summary>Never used: <c>DrainOnceAsync</c> receives its dependencies directly.</summary>
    private sealed class ThrowingScopeFactory : Microsoft.Extensions.DependencyInjection.IServiceScopeFactory
    {
        public Microsoft.Extensions.DependencyInjection.IServiceScope CreateScope()
            => throw new NotSupportedException();
    }
}
