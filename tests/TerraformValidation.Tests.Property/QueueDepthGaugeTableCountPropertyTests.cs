using System.Diagnostics.Metrics;
using FsCheck;
using FsCheck.Fluent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 6: Queue-depth gauge equals table count
///
/// For any state of the outbox and dead-letter tables — arbitrary numbers of pending outbox rows,
/// delivered outbox rows, and dead-letter rows — the <c>outbox.pending.count</c> observable gauge
/// equals the number of <c>outbox_messages</c> rows whose status is
/// <see cref="OutboxMessage.StatusPending"/> (delivered rows excluded), and the
/// <c>deadletter.count</c> gauge equals the <c>dead_letter_messages</c> row count.
///
/// The property also covers transitions: marking an arbitrary subset of pending rows delivered
/// lowers the pending gauge by exactly that many and leaves the dead-letter gauge unchanged, so the
/// gauges track table state rather than a snapshot taken at construction.
///
/// Component under test: <see cref="PlatformMetrics"/>'s observable gauges, read through a
/// <see cref="MeterListener"/> with <see cref="MeterListener.RecordObservableInstruments"/> — the
/// same collection path the OpenTelemetry SDK uses — over a real EF Core context (InMemory provider)
/// resolved through the metrics instance's <see cref="IServiceScopeFactory"/>.
///
/// Validates: Requirements 2.4, 8.4
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
public class QueueDepthGaugeTableCountPropertyTests
{
    /// <summary>A table state plus the transition applied to it: how many pending rows get delivered.</summary>
    private sealed record Scenario(int Pending, int Delivered, int DeadLettered, int MarkDelivered);

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 6")]
    public FsCheck.Property QueueDepthGauges_EqualPendingOutboxAndDeadLetterTableCounts()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            using var provider = NewProvider($"gauge-prop-{Guid.NewGuid():N}");

            var pendingIds = Seed(provider, scenario);

            var metrics = provider.GetRequiredService<PlatformMetrics>();
            using var reader = new GaugeReader(metrics.Meter);

            var pendingBefore = reader.Read(PlatformMetrics.OutboxPendingCountName);
            var deadLetterBefore = reader.Read(PlatformMetrics.DeadLetterCountName);

            // Transition: mark an arbitrary prefix of the pending rows delivered.
            MarkDelivered(provider, pendingIds.Take(scenario.MarkDelivered));

            var pendingAfter = reader.Read(PlatformMetrics.OutboxPendingCountName);
            var deadLetterAfter = reader.Read(PlatformMetrics.DeadLetterCountName);

            var expectedPendingAfter = scenario.Pending - scenario.MarkDelivered;

            // Requirement 2.4: pending gauge == rows with status = pending (delivered excluded).
            // Requirement 8.4: dead-letter gauge == dead_letter_messages row count.
            var holds =
                pendingBefore == scenario.Pending &&
                deadLetterBefore == scenario.DeadLettered &&
                pendingAfter == expectedPendingAfter &&
                deadLetterAfter == scenario.DeadLettered;

            return holds
                .Label(
                    $"pending={scenario.Pending} delivered={scenario.Delivered} " +
                    $"deadLettered={scenario.DeadLettered} markDelivered={scenario.MarkDelivered} | " +
                    $"gauge before: pending={Show(pendingBefore)} (expected {scenario.Pending}), " +
                    $"deadletter={Show(deadLetterBefore)} (expected {scenario.DeadLettered}) | " +
                    $"gauge after: pending={Show(pendingAfter)} (expected {expectedPendingAfter}), " +
                    $"deadletter={Show(deadLetterAfter)} (expected {scenario.DeadLettered})")
                .Classify(scenario.Pending == 0, "empty outbox queue")
                .Classify(scenario.DeadLettered == 0, "empty dead-letter store")
                .Classify(scenario.Delivered > 0, "delivered rows present")
                .Classify(scenario.MarkDelivered > 0, "drains pending rows");
        });
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Table states are constrained to small row counts: the property is about counting, so the
    /// interesting space is the boundaries (empty tables, delivered-only rows, full drain) rather
    /// than table size. <c>MarkDelivered</c> is constrained to at most <c>Pending</c> so the
    /// transition is always applicable.
    /// </summary>
    private static Gen<Scenario> ScenarioGen() =>
        from pending in Gen.Choose(0, 12)
        from delivered in Gen.Choose(0, 8)
        from deadLettered in Gen.Choose(0, 8)
        from markDelivered in Gen.Choose(0, pending)
        select new Scenario(pending, delivered, deadLettered, markDelivered);

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Collects observable-gauge values for a single <see cref="PlatformMetrics"/> instance. The
    /// listener is scoped to that instance's meter object, so concurrently live platform meters
    /// created by sibling tests cannot contaminate the readings.
    /// </summary>
    private sealed class GaugeReader : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly Dictionary<string, long> _values = new();

        public GaugeReader(Meter meter)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter, meter))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };

            _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
                _values[instrument.Name] = value);

            _listener.Start();
        }

        /// <summary>Forces a collection cycle and returns the value observed for <paramref name="instrument"/>.</summary>
        public long? Read(string instrument)
        {
            _values.Clear();
            _listener.RecordObservableInstruments();
            return _values.TryGetValue(instrument, out var value) ? value : null;
        }

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>
    /// Builds a provider whose scoped <see cref="PlatformDbContext"/> resolves to a single in-memory
    /// database, with <see cref="PlatformMetrics"/> wired to its scope factory exactly as the
    /// Infrastructure registration does.
    /// </summary>
    private static ServiceProvider NewProvider(string dbName)
    {
        var services = new ServiceCollection();
        services.AddDbContext<PlatformDbContext>(options => options.UseInMemoryDatabase(dbName));
        services.AddSingleton<PlatformMetrics>();
        return services.BuildServiceProvider();
    }

    /// <summary>Seeds the scenario's rows and returns the ids of the pending outbox rows.</summary>
    private static List<Guid> Seed(IServiceProvider provider, Scenario scenario)
    {
        var pendingIds = new List<Guid>(scenario.Pending);

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();

        for (var i = 0; i < scenario.Pending; i++)
        {
            var message = Message(OutboxMessage.StatusPending);
            pendingIds.Add(message.Id);
            db.OutboxMessages.Add(message);
        }

        // Delivered rows are not queue depth and must never be counted by the pending gauge.
        for (var i = 0; i < scenario.Delivered; i++)
        {
            db.OutboxMessages.Add(Message(OutboxMessage.StatusDelivered, DateTime.UtcNow));
        }

        for (var i = 0; i < scenario.DeadLettered; i++)
        {
            db.DeadLetterMessages.Add(DeadLetter());
        }

        db.SaveChanges();
        return pendingIds;
    }

    private static void MarkDelivered(IServiceProvider provider, IEnumerable<Guid> ids)
    {
        var targets = ids.ToArray();
        if (targets.Length == 0) return;

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();

        foreach (var stored in db.OutboxMessages.Where(m => targets.Contains(m.Id)))
        {
            stored.Status = OutboxMessage.StatusDelivered;
            stored.DeliveredAt = DateTime.UtcNow;
        }

        db.SaveChanges();
    }

    private static OutboxMessage Message(string status, DateTime? deliveredAt = null)
    {
        var message = OutboxMessage.For(Guid.NewGuid(), "run.applied", new { n = 1 });
        message.Status = status;
        message.DeliveredAt = deliveredAt;
        return message;
    }

    private static DeadLetterMessage DeadLetter()
    {
        var dead = DeadLetterMessage.From(Message(OutboxMessage.StatusPending), "boom");
        dead.DeadLetteredAt = DateTime.UtcNow;
        return dead;
    }

    private static string Show(long? value) => value?.ToString() ?? "<no measurement>";
}
