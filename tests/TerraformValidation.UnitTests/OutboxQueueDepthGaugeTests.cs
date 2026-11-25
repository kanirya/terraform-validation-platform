using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the outbox/dead-letter queue-depth observable gauges (Requirements 2.4, 8.4).
/// Gauges are read by attaching a <see cref="MeterListener"/> to the platform meter and calling
/// <see cref="MeterListener.RecordObservableInstruments"/>, which invokes the observe callbacks the
/// same way the OpenTelemetry SDK does on collection.
/// </summary>
public class OutboxQueueDepthGaugeTests
{
    /// <summary>
    /// Collects observable-gauge values for a single <see cref="PlatformMetrics"/> instance. The
    /// listener is scoped to that instance's meter object, so other live platform meters (created by
    /// sibling tests) cannot contaminate the readings.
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

        /// <summary>Forces a collection cycle and returns the value seen for <paramref name="instrument"/>.</summary>
        public long? Read(string instrument)
        {
            _values.Clear();
            _listener.RecordObservableInstruments();
            return _values.TryGetValue(instrument, out var value) ? value : null;
        }

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>
    /// Builds a provider whose scoped <see cref="PlatformDbContext"/> resolves to a single
    /// in-memory database, and a <see cref="PlatformMetrics"/> wired to its scope factory.
    /// </summary>
    private static ServiceProvider NewProvider(string dbName)
    {
        var services = new ServiceCollection();
        services.AddDbContext<PlatformDbContext>(options => options.UseInMemoryDatabase(dbName));
        services.AddSingleton<PlatformMetrics>();
        return services.BuildServiceProvider();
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

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(3, 2)]
    [InlineData(5, 7)]
    public void Gauges_ReportPendingOutboxAndDeadLetterTableCounts(int pending, int deadLettered)
    {
        var dbName = $"gauge-{Guid.NewGuid():N}";
        using var provider = NewProvider(dbName);

        using (var seedScope = provider.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<PlatformDbContext>();

            for (var i = 0; i < pending; i++)
            {
                db.OutboxMessages.Add(Message(OutboxMessage.StatusPending));
            }

            // Delivered rows are not queue depth and must not be counted.
            db.OutboxMessages.Add(Message(OutboxMessage.StatusDelivered, DateTime.UtcNow));

            for (var i = 0; i < deadLettered; i++)
            {
                db.DeadLetterMessages.Add(DeadLetter());
            }

            db.SaveChanges();
        }

        var metrics = provider.GetRequiredService<PlatformMetrics>();
        using var reader = new GaugeReader(metrics.Meter);

        Assert.Equal(pending, reader.Read(PlatformMetrics.OutboxPendingCountName));
        Assert.Equal(deadLettered, reader.Read(PlatformMetrics.DeadLetterCountName));
    }

    [Fact]
    public void Gauges_TrackTableCountsAsRowsChange()
    {
        var dbName = $"gauge-{Guid.NewGuid():N}";
        using var provider = NewProvider(dbName);
        var metrics = provider.GetRequiredService<PlatformMetrics>();
        using var reader = new GaugeReader(metrics.Meter);

        Assert.Equal(0, reader.Read(PlatformMetrics.OutboxPendingCountName));

        Guid pendingId;
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var message = Message(OutboxMessage.StatusPending);
            pendingId = message.Id;
            db.OutboxMessages.Add(message);
            db.SaveChanges();
        }

        Assert.Equal(1, reader.Read(PlatformMetrics.OutboxPendingCountName));

        // Marking it delivered drains the queue depth back to zero.
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var stored = db.OutboxMessages.Single(m => m.Id == pendingId);
            stored.Status = OutboxMessage.StatusDelivered;
            stored.DeliveredAt = DateTime.UtcNow;
            db.SaveChanges();
        }

        Assert.Equal(0, reader.Read(PlatformMetrics.OutboxPendingCountName));
    }

    [Fact]
    public void Gauges_ReportNoMeasurement_WhenDatabaseIsUnavailable()
    {
        var dbName = $"gauge-{Guid.NewGuid():N}";
        var provider = NewProvider(dbName);
        var metrics = provider.GetRequiredService<PlatformMetrics>();
        using var reader = new GaugeReader(metrics.Meter);

        // Disposing the provider makes scope creation/resolution fail; the callback must swallow it
        // and report nothing rather than throwing out of the metrics collection loop.
        provider.Dispose();

        Assert.Null(reader.Read(PlatformMetrics.OutboxPendingCountName));
        Assert.Null(reader.Read(PlatformMetrics.DeadLetterCountName));
    }

    [Fact]
    public void Gauges_ReportNoMeasurement_WhenNoScopeFactoryIsAvailable()
    {
        using var metrics = new PlatformMetrics();
        using var reader = new GaugeReader(metrics.Meter);

        Assert.Null(reader.Read(PlatformMetrics.OutboxPendingCountName));
        Assert.Null(reader.Read(PlatformMetrics.DeadLetterCountName));
    }
}
