using FsCheck;
using FsCheck.Fluent;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 2: At-least-once delivery with idempotent end-state equivalence
///
/// For any set of pending outbox messages and any redelivery multiplicities — each message delivered
/// one or more times, in the drainer's claim order, with duplicates interleaved across drain rounds —
/// a consumer that guards its side effect with
/// <see cref="IProcessedEventStore.TryMarkProcessedAsync"/> reaches exactly the end state produced by
/// delivering every message exactly once. Concretely:
///
/// <list type="bullet">
///   <item>every enqueued message is delivered at least once (Requirement 6.4);</item>
///   <item>the stable event id is identical on every delivery attempt of a message (Requirement 6.5);</item>
///   <item>redeliveries apply no additional side effect, so the applied set equals the exactly-once
///         reference run (Requirement 7.1);</item>
///   <item>once a message is marked delivered it is never claimed again (Requirement 7.3).</item>
/// </list>
///
/// Redelivery is modelled the way it actually happens under at-least-once semantics: the consumer
/// performs its side effect and then, for a generated number of attempts, the acknowledgement is
/// lost (worker crash before <see cref="OutboxDrainer.MarkDeliveredAsync"/>), so the row stays
/// pending and the next claim hands it over again.
///
/// Component under test: <see cref="OutboxDrainer"/> plus <see cref="ProcessedEventStore"/> over a
/// real EF Core context (InMemory provider), following the sibling outbox property tests.
///
/// Validates: Requirements 6.4, 6.5, 7.1, 7.3
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
public class OutboxAtLeastOnceIdempotentEndStatePropertyTests
{
    private const string Consumer = "outbox-idempotency-property-consumer";

    private static readonly DateTime Now = new(2026, 4, 2, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Fixed aggregate pool so counterexample labels stay readable and shrinking is stable.</summary>
    private static readonly Guid[] AggregatePool =
    {
        new("aaaaaaaa-0000-0000-0000-000000000001"),
        new("22222222-0000-0000-0000-000000000002"),
        new("dddddddd-0000-0000-0000-000000000003")
    };

    /// <summary>
    /// One planned outbox message. <paramref name="LostAcks"/> is how many times its
    /// acknowledgement is lost after the consumer ran, so its delivery multiplicity is
    /// <c>LostAcks + 1</c>.
    /// </summary>
    private sealed record PlannedMessage(int Index, int AggregateIndex, string EventType, int LostAcks)
    {
        public Guid AggregateId => AggregatePool[AggregateIndex];

        /// <summary>Unique payload, so an applied side effect is attributable to exactly one event.</summary>
        public string Payload => $"{{\"event\":{Index},\"aggregate\":\"{AggregateId}\"}}";
    }

    private sealed record Scenario(IReadOnlyList<PlannedMessage> Messages, int BatchSize);

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 2")]
    public FsCheck.Property AtLeastOnceDeliveryWithDuplicates_ReachesTheExactlyOnceEndState()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var failures = new List<string>();

            // ---- exactly-once reference run -------------------------------------------------
            var reference = RunExactlyOnce(scenario);

            // ---- at-least-once run with generated redelivery multiplicities -----------------
            using var db = NewDb("atleastonce");
            var enqueued = Enqueue(db, scenario);   // payload -> stable event id
            var drainer = new OutboxDrainer(db);
            var ledger = new ProcessedEventStore(db);

            var applied = new List<string>();               // side effects actually performed
            var deliveries = new List<Guid>();              // every delivery attempt, in order
            var observedIds = new Dictionary<string, HashSet<Guid>>();  // payload -> ids seen
            var delivered = new HashSet<Guid>();            // ids already marked delivered
            var lostAcksRemaining = scenario.Messages.ToDictionary(m => enqueued[m.Payload], m => m.LostAcks);

            // Bounded so a claim/ack defect surfaces as a failed property, not a hung test.
            var maxRounds = scenario.Messages.Sum(m => m.LostAcks + 1) + scenario.Messages.Count + 4;
            var rounds = 0;

            while (rounds++ < maxRounds)
            {
                var claimed = Await(drainer.ClaimPendingAsync(scenario.BatchSize, Now, CancellationToken.None));
                if (claimed.Count == 0) break;

                foreach (var message in claimed)
                {
                    // Requirement 7.3: a delivered row is out of the claim set for good.
                    if (delivered.Contains(message.Id))
                        failures.Add($"re-claimed an already delivered message {Short(message.Id)}");

                    deliveries.Add(message.Id);

                    // Requirement 6.5: the id observed for this event never changes.
                    if (!observedIds.TryGetValue(message.Payload, out var ids))
                        observedIds[message.Payload] = ids = new HashSet<Guid>();
                    ids.Add(message.Id);

                    // The consumer guards its side effect with the idempotency ledger.
                    var firstTime = Await(ledger.TryMarkProcessedAsync(message.Id, Consumer, CancellationToken.None));
                    if (firstTime) applied.Add(message.Payload);

                    if (lostAcksRemaining[message.Id] > 0)
                    {
                        // Acknowledgement lost: the row stays pending and will be redelivered.
                        lostAcksRemaining[message.Id]--;
                    }
                    else
                    {
                        Await(drainer.MarkDeliveredAsync(message.Id, Now, CancellationToken.None));
                        delivered.Add(message.Id);
                    }
                }
            }

            if (rounds > maxRounds)
                failures.Add($"drain did not settle within {maxRounds} rounds");

            // ---- Requirement 6.4: every enqueued message was delivered at least once --------
            var undelivered = enqueued.Values.Where(id => !deliveries.Contains(id)).ToArray();
            if (undelivered.Length > 0)
                failures.Add($"never delivered: [{string.Join(",", undelivered.Select(Short))}]");

            // Requirement 6.4: an unacknowledged message really is handed over again, so the
            // generated multiplicity (lost acks + 1) is what the consumer actually saw.
            var expectedDeliveries = scenario.Messages.Sum(m => m.LostAcks + 1);
            if (deliveries.Count != expectedDeliveries)
                failures.Add($"deliveries={deliveries.Count} expected={expectedDeliveries} (redelivery multiplicity)");

            // ---- Requirement 6.5: stable event id across all attempts ----------------------
            foreach (var (payload, ids) in observedIds)
            {
                if (ids.Count != 1)
                    failures.Add($"event id changed across attempts for {payload}: [{string.Join(",", ids.Select(Short))}]");
                else if (ids.Single() != enqueued[payload])
                    failures.Add($"delivered id {Short(ids.Single())} != enqueued id {Short(enqueued[payload])} for {payload}");
            }

            // ---- Requirement 7.1: duplicates add no side effect; end state == exactly once --
            if (!applied.OrderBy(p => p).SequenceEqual(reference.OrderBy(p => p)))
                failures.Add($"end state differs from exactly-once run: applied={applied.Count} reference={reference.Count}");

            if (applied.Count != applied.Distinct().Count())
                failures.Add("a side effect was applied more than once");

            // One ledger row per event, regardless of delivery multiplicity.
            var ledgerRows = db.ProcessedEvents.AsNoTracking().Count(e => e.Consumer == Consumer);
            if (ledgerRows != scenario.Messages.Count)
                failures.Add($"ledger rows={ledgerRows} expected={scenario.Messages.Count}");

            // ---- Requirement 7.3: nothing is left claimable and every row is terminal -------
            var leftover = Await(drainer.ClaimPendingAsync(scenario.Messages.Count + 8, Now, CancellationToken.None));
            if (leftover.Count != 0)
                failures.Add($"{leftover.Count} message(s) still claimable after the drain settled");

            var notMarked = db.OutboxMessages.AsNoTracking()
                .Where(m => m.Status != OutboxMessage.StatusDelivered || m.DeliveredAt == null)
                .Select(m => m.Id)
                .ToArray();
            if (notMarked.Length > 0)
                failures.Add($"not marked delivered: [{string.Join(",", notMarked.Select(Short))}]");

            var duplicateDeliveries = deliveries.Count - scenario.Messages.Count;

            return (failures.Count == 0)
                .Label(
                    $"messages={scenario.Messages.Count} batchSize={scenario.BatchSize} " +
                    $"multiplicities=[{string.Join(",", scenario.Messages.Select(m => m.LostAcks + 1))}] " +
                    $"deliveries={deliveries.Count} duplicates={duplicateDeliveries} " +
                    $"applied={applied.Count} reference={reference.Count} rounds={rounds} " +
                    $"failures=[{string.Join(" | ", failures)}]")
                .Classify(duplicateDeliveries > 0, "redelivered at least one message")
                .Classify(scenario.Messages.All(m => m.LostAcks == 0), "no duplicates")
                .Classify(scenario.BatchSize < scenario.Messages.Count, "partial batch")
                .Classify(scenario.Messages.Select(m => m.AggregateIndex).Distinct().Count() > 1, "multiple aggregates");
        });
    }

    // ---------------------------------------------------------------------------------------
    // Reference model: deliver every message exactly once
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// The baseline the property compares against: the same messages, each claimed and delivered
    /// exactly once through the same guarded consumer. Returns the applied side effects.
    /// </summary>
    private static List<string> RunExactlyOnce(Scenario scenario)
    {
        using var db = NewDb("exactlyonce");
        Enqueue(db, scenario);

        var drainer = new OutboxDrainer(db);
        var ledger = new ProcessedEventStore(db);
        var applied = new List<string>();

        while (true)
        {
            var claimed = Await(drainer.ClaimPendingAsync(scenario.BatchSize, Now, CancellationToken.None));
            if (claimed.Count == 0) break;

            foreach (var message in claimed)
            {
                if (Await(ledger.TryMarkProcessedAsync(message.Id, Consumer, CancellationToken.None)))
                    applied.Add(message.Payload);

                Await(drainer.MarkDeliveredAsync(message.Id, Now, CancellationToken.None));
            }
        }

        return applied;
    }

    // ---------------------------------------------------------------------------------------
    // Construction
    // ---------------------------------------------------------------------------------------

    /// <summary>Persists the planned messages as pending outbox rows; returns payload -> event id.</summary>
    private static Dictionary<string, Guid> Enqueue(PlatformDbContext db, Scenario scenario)
    {
        var ids = new Dictionary<string, Guid>();
        long sequence = 0;

        foreach (var planned in scenario.Messages)
        {
            var message = OutboxMessage.For(planned.AggregateId, planned.EventType, planned.Payload);
            message.Sequence = ++sequence;   // the database identity column in production

            db.OutboxMessages.Add(message);
            db.SaveChanges();

            ids[planned.Payload] = message.Id;
        }

        return ids;
    }

    private static PlatformDbContext NewDb(string prefix) =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"outbox-{prefix}-{Guid.NewGuid():N}")
            .Options);

    private static T Await<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static void Await(Task task) => task.GetAwaiter().GetResult();

    private static string Short(Guid id) => id.ToString()[..8];

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private static Gen<Scenario> ScenarioGen() =>
        from messageCount in Gen.Choose(1, 8)
        from aggregateIndices in Gen.ArrayOf(Gen.Choose(0, AggregatePool.Length - 1), messageCount)
        from eventTypes in Gen.ArrayOf(EventTypeGen(), messageCount)
        from lostAcks in Gen.ArrayOf(LostAckGen(), messageCount)
        from batchSize in Gen.Choose(1, messageCount + 2)
        select new Scenario(
            Enumerable.Range(0, messageCount)
                .Select(i => new PlannedMessage(i, aggregateIndices[i], eventTypes[i], lostAcks[i]))
                .ToArray(),
            batchSize);

    private static Gen<string> EventTypeGen() =>
        Gen.Elements("run.applied", "run.planned", "audit.entry", "workspace.created", "policy.evaluated");

    /// <summary>
    /// Redelivery multiplicity minus one: mostly a single delivery, often one or two redeliveries,
    /// occasionally more, so both the exactly-once and heavily-duplicated regimes are covered.
    /// </summary>
    private static Gen<int> LostAckGen() =>
        Gen.Frequency(
            (3, Gen.Constant(0)),
            (3, Gen.Constant(1)),
            (2, Gen.Constant(2)),
            (1, Gen.Choose(3, 4)));
}
