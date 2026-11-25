using FsCheck;
using FsCheck.Fluent;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 3: Per-aggregate ordering
///
/// For any set of pending outbox messages spread across multiple aggregates — inserted in arbitrary
/// order, with arbitrary (distinct, database-identity-like) sequence numbers, and claimed with an
/// arbitrary batch size — <see cref="OutboxDrainer.ClaimPendingAsync"/> returns the batch such that,
/// for every aggregate, that aggregate's claimed messages appear in strictly ascending
/// <see cref="OutboxMessage.Sequence"/> order.
///
/// Component under test: <see cref="OutboxDrainer"/> over a real EF Core context (InMemory provider),
/// so the claim query's <c>OrderBy(aggregate_id).ThenBy(sequence)</c> is exercised through the
/// provider rather than asserted on a hand-built list.
///
/// Validates: Requirements 7.2
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
public class OutboxPerAggregateOrderingPropertyTests
{
    private static readonly DateTime Now = new(2026, 3, 7, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Fixed aggregate id pool so counterexample labels stay readable and shrinking is stable.
    /// The ids are deliberately not in ascending order relative to their index, so a claim that
    /// merely preserved insertion order could not accidentally satisfy the property.
    /// </summary>
    private static readonly Guid[] AggregatePool =
    {
        new("77777777-0000-0000-0000-000000000001"),
        new("11111111-0000-0000-0000-000000000002"),
        new("cccccccc-0000-0000-0000-000000000003"),
        new("44444444-0000-0000-0000-000000000004"),
        new("99999999-0000-0000-0000-000000000005")
    };

    /// <summary>One planned pending message: which aggregate it belongs to and its persisted sequence.</summary>
    private sealed record PlannedMessage(int AggregateIndex, long Sequence, bool HasElapsedRetry)
    {
        public Guid AggregateId => AggregatePool[AggregateIndex];
    }

    /// <summary>A whole scenario: the messages, the order they are inserted in, and the claim batch size.</summary>
    private sealed record Scenario(IReadOnlyList<PlannedMessage> InsertionOrder, int AggregateCount, int BatchSize);

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 3")]
    public FsCheck.Property ClaimPendingAsync_ReturnsEachAggregatesMessagesInStrictlyAscendingSequenceOrder()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            using var db = NewDb();

            // Insertion order is arbitrary and independent of (aggregate_id, sequence).
            foreach (var planned in scenario.InsertionOrder)
            {
                db.OutboxMessages.Add(ToMessage(planned));
                db.SaveChanges();
            }

            var claimed = new OutboxDrainer(db)
                .ClaimPendingAsync(scenario.BatchSize, Now, CancellationToken.None)
                .GetAwaiter().GetResult();

            // Requirement 7.2: within each aggregate, sequences must strictly increase.
            var offenders = claimed
                .GroupBy(m => m.AggregateId)
                .Select(g => new
                {
                    AggregateId = g.Key,
                    Sequences = g.Select(m => m.Sequence).ToArray()
                })
                .Where(g => !IsStrictlyAscending(g.Sequences))
                .ToArray();

            var perAggregateOrderingHolds = offenders.Length == 0;

            return perAggregateOrderingHolds
                .Label(
                    $"aggregates={scenario.AggregateCount} messages={scenario.InsertionOrder.Count} " +
                    $"batchSize={scenario.BatchSize} " +
                    $"inserted=[{Describe(scenario.InsertionOrder.Select(p => (p.AggregateId, p.Sequence)))}] " +
                    $"claimed=[{Describe(claimed.Select(m => (m.AggregateId, m.Sequence)))}] " +
                    $"outOfOrder=[{string.Join("; ", offenders.Select(o => $"{Short(o.AggregateId)}:{string.Join(",", o.Sequences)}"))}]")
                .Classify(scenario.BatchSize < scenario.InsertionOrder.Count, "partial batch")
                .Classify(scenario.AggregateCount == 1, "single aggregate")
                .Classify(scenario.InsertionOrder.Any(p => p.HasElapsedRetry), "includes retried messages");
        });
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private static Gen<Scenario> ScenarioGen() =>
        from aggregateCount in Gen.Choose(1, AggregatePool.Length)
        from messageCount in Gen.Choose(1, 24)
        // Distinct, ascending sequence values, mirroring the database identity column: each insert
        // gets a strictly larger sequence than every earlier insert, across all aggregates.
        from gaps in Gen.ArrayOf(Gen.Choose(1, 7), messageCount)
        from aggregateIndices in Gen.ArrayOf(Gen.Choose(0, aggregateCount - 1), messageCount)
        from elapsedRetryFlags in Gen.ArrayOf(ArbMap.Default.GeneratorFor<bool>(), messageCount)
        // Sort keys produce an arbitrary insertion order, decoupled from (aggregate_id, sequence).
        from insertionKeys in Gen.ArrayOf(Gen.Choose(0, 1_000), messageCount)
        from batchSize in Gen.Choose(1, messageCount + 4)
        select BuildScenario(aggregateCount, gaps, aggregateIndices, elapsedRetryFlags, insertionKeys, batchSize);

    private static Scenario BuildScenario(
        int aggregateCount,
        int[] gaps,
        int[] aggregateIndices,
        bool[] elapsedRetryFlags,
        int[] insertionKeys,
        int batchSize)
    {
        var planned = new List<PlannedMessage>(gaps.Length);
        long sequence = 0;
        for (var i = 0; i < gaps.Length; i++)
        {
            sequence += gaps[i];
            planned.Add(new PlannedMessage(aggregateIndices[i], sequence, elapsedRetryFlags[i]));
        }

        // Stable-sort by the generated key, then by a secondary generated-order tiebreak, so the
        // insertion order is arbitrary but reproducible for a given counterexample.
        var insertionOrder = planned
            .Select((p, i) => (Planned: p, Key: insertionKeys[i], Index: i))
            .OrderBy(x => x.Key)
            .ThenByDescending(x => x.Index)
            .Select(x => x.Planned)
            .ToArray();

        return new Scenario(insertionOrder, aggregateCount, batchSize);
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"outbox-order-{Guid.NewGuid():N}")
            .Options);

    /// <summary>
    /// A pending message with its database-assigned sequence, either never retried
    /// (<c>next_retry_at = null</c>) or with an elapsed backoff window, so it is due at
    /// <see cref="Now"/> and therefore claimable.
    /// </summary>
    private static OutboxMessage ToMessage(PlannedMessage planned)
    {
        var message = OutboxMessage.For(planned.AggregateId, "run.applied", new { seq = planned.Sequence });
        message.Sequence = planned.Sequence;

        if (planned.HasElapsedRetry)
        {
            message.RetryCount = 1;
            message.NextRetryAt = Now.AddSeconds(-1);
        }

        return message;
    }

    private static bool IsStrictlyAscending(long[] sequences)
    {
        for (var i = 1; i < sequences.Length; i++)
        {
            if (sequences[i] <= sequences[i - 1]) return false;
        }

        return true;
    }

    private static string Describe(IEnumerable<(Guid AggregateId, long Sequence)> messages) =>
        string.Join(" ", messages.Select(m => $"{Short(m.AggregateId)}#{m.Sequence}"));

    private static string Short(Guid aggregateId) => aggregateId.ToString()[..8];
}
