using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Tests.Unit.Observability;

namespace TerraformValidation.Tests.Unit.Persistence;

/// <summary>
/// Unit tests for <see cref="OutboxWriter"/> (Requirements 6.1, 6.2). The full atomicity guarantee
/// against a real PostgreSQL transaction is covered by the outbox atomicity property test; these
/// tests pin the change-tracker contract the guarantee rests on: enqueue tracks an insert and never
/// saves on its own.
/// </summary>
public class OutboxWriterTests
{
    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"outbox-writer-{Guid.NewGuid():N}")
            .Options);

    private static OutboxMessage NewMessage() =>
        OutboxMessage.For(Guid.NewGuid(), "run.state.changed", new { state = "applied" }, "corr-1");

    [Fact]
    public void Enqueue_TracksMessageAsAdded_WithoutPersisting()
    {
        using var db = NewDb();
        var writer = new OutboxWriter(db);
        var message = NewMessage();

        writer.Enqueue(message);

        Assert.Equal(EntityState.Added, db.Entry(message).State);
        // Nothing flushed yet: persistence must wait for the caller's SaveChanges.
        Assert.Equal(0, db.OutboxMessages.AsNoTracking().Count());
    }

    [Fact]
    public void Enqueue_PersistsRow_WhenEnclosingSaveChangesCommits()
    {
        using var db = NewDb();
        var writer = new OutboxWriter(db);
        var message = NewMessage();

        writer.Enqueue(message);
        db.SaveChanges();

        var persisted = db.OutboxMessages.AsNoTracking().Single();
        Assert.Equal(message.Id, persisted.Id);
        Assert.Equal(OutboxMessage.StatusPending, persisted.Status);
    }

    [Fact]
    public void Enqueue_DoesNotPersistRow_WhenEnclosingUnitOfWorkIsDiscarded()
    {
        using var db = NewDb();
        var writer = new OutboxWriter(db);

        writer.Enqueue(NewMessage());
        // Caller abandons the unit of work instead of saving (the in-process analogue of a rollback).
        db.ChangeTracker.Clear();
        db.SaveChanges();

        Assert.Empty(db.OutboxMessages.AsNoTracking().ToList());
    }

    [Fact]
    public void Enqueue_FillsRequiredDefaults_ForHandBuiltMessage()
    {
        using var db = NewDb();
        var writer = new OutboxWriter(db);
        var message = new OutboxMessage
        {
            AggregateId = Guid.NewGuid(),
            EventType = "run.state.changed",
            Payload = "{}",
            Status = string.Empty,
        };

        writer.Enqueue(message);

        Assert.NotEqual(Guid.Empty, message.Id);
        Assert.Equal(OutboxMessage.StatusPending, message.Status);
        Assert.NotEqual(default, message.CreatedAt);
    }

    [Fact]
    public void Enqueue_IsIdempotentForAnAlreadyTrackedMessage()
    {
        using var db = NewDb();
        var writer = new OutboxWriter(db);
        var message = NewMessage();

        writer.Enqueue(message);
        writer.Enqueue(message);
        db.SaveChanges();

        Assert.Single(db.OutboxMessages.AsNoTracking().ToList());
    }

    [Fact]
    public void Enqueue_Throws_OnNullMessage()
    {
        using var db = NewDb();
        var writer = new OutboxWriter(db);

        Assert.Throws<ArgumentNullException>(() => writer.Enqueue(null!));
    }

    // ---------------------------------------------------------------------------------------
    // Trace / correlation stamping on enqueue (Requirements 1.3, 3.4)
    // ---------------------------------------------------------------------------------------

    [Fact]
    public void Enqueue_StampsAmbientCorrelationId_WhenTheCallerSuppliedNone()
    {
        using var db = NewDb();
        var writer = new OutboxWriter(db);
        var message = OutboxMessage.For(Guid.NewGuid(), "run.state.changed", new { state = "applied" });

        using (CorrelationContext.BeginScope("ambient-corr"))
        {
            writer.Enqueue(message);
        }

        Assert.Equal("ambient-corr", message.CorrelationId);
    }

    [Fact]
    public void Enqueue_PreservesCallerSuppliedCorrelationId_OverTheAmbientOne()
    {
        using var db = NewDb();
        var writer = new OutboxWriter(db);
        var message = OutboxMessage.For(
            Guid.NewGuid(), "run.state.changed", new { state = "applied" }, correlationId: "explicit-corr");

        using (CorrelationContext.BeginScope("ambient-corr"))
        {
            writer.Enqueue(message);
        }

        Assert.Equal("explicit-corr", message.CorrelationId);
    }

    [Fact]
    public void Enqueue_StampsCurrentTraceParent_WhenTheCallerSuppliedNone()
    {
        using var capture = new ActivityCapture(ObservabilityRegistration.ActivitySourceName);
        using var activity = PlatformTracing.Source.StartActivity("enqueue");
        Assert.NotNull(activity);

        using var db = NewDb();
        var writer = new OutboxWriter(db);
        var message = OutboxMessage.For(Guid.NewGuid(), "run.state.changed", new { state = "applied" });

        writer.Enqueue(message);

        // The persisted value is the W3C traceparent of the enqueueing span, and it round-trips
        // back into the same trace on the consuming side.
        Assert.Equal(activity!.Id, message.TraceContext);
        Assert.True(PlatformTracing.TryParseTraceParent(message.TraceContext, out var parsed));
        Assert.Equal(activity.TraceId, parsed.TraceId);
        Assert.Equal(activity.SpanId, parsed.SpanId);
    }

    [Fact]
    public void Enqueue_LeavesTraceContextNull_WhenThereIsNoAmbientActivity()
    {
        Activity.Current = null;

        using var db = NewDb();
        var writer = new OutboxWriter(db);
        var message = OutboxMessage.For(Guid.NewGuid(), "run.state.changed", new { state = "applied" });

        writer.Enqueue(message);

        Assert.Null(message.TraceContext);
    }
}
