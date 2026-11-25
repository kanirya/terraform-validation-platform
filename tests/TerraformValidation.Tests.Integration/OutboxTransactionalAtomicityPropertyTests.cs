using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;
using Xunit.Abstractions;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Feature: platform-hardening, Property 1: Outbox transactional atomicity
///
/// For any sequence of operations that pair a state change (an <c>organizations</c> insert) with
/// <see cref="OutboxWriter.Enqueue"/>d outbox events inside one PostgreSQL transaction — with an
/// arbitrary number of operations, an arbitrary number of events per operation, arbitrary
/// intermediate <c>SaveChanges</c> flushes, and an arbitrary commit/rollback outcome — the
/// <c>outbox_messages</c> rows are persisted <b>if and only if</b> the enclosing transaction
/// commits. A committed transaction persists exactly the enqueued events (Requirement 6.1); a
/// rolled-back transaction leaves neither an outbox row nor the state change (Requirement 6.2).
///
/// The property also asserts that, while the transaction is still open, a second connection cannot
/// see the enqueued rows: that is what proves the writer enlisted the row in the caller's
/// transaction rather than committing it out-of-band.
///
/// Component under test: <see cref="OutboxWriter"/> over a real PostgreSQL instance
/// (Testcontainers), because the atomicity guarantee is a database transaction property that an
/// in-memory provider cannot express.
///
/// Docker is optional locally: when the engine is unreachable the property returns early with a
/// clear skip message (see <see cref="ContainerAvailability_IsReported"/>) instead of failing.
///
/// Validates: Requirements 6.1, 6.2
/// </summary>
[Trait("Feature", "platform-hardening")]
[Collection(PostgresContainerCollection.Name)]
public class OutboxTransactionalAtomicityPropertyTests
{
    /// <summary>Design Testing Strategy default: minimum 100 iterations per property.</summary>
    private const int MaxTest = 100;

    private const string EventType = "run.applied";

    private readonly PostgresContainerFixture _postgres;
    private readonly ITestOutputHelper _output;

    public OutboxTransactionalAtomicityPropertyTests(PostgresContainerFixture postgres, ITestOutputHelper output)
    {
        _postgres = postgres;
        _output = output;
    }

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    [Property(MaxTest = MaxTest, QuietOnSuccess = true)]
    [Trait("Property", "Property 1")]
    public FsCheck.Property OutboxRows_ArePersisted_IfAndOnlyIfTheEnclosingTransactionCommits()
    {
        if (!_postgres.Available)
        {
            _output.WriteLine(SkipMessage);

            // Nothing to assert without a database; the availability fact below records the skip.
            return Prop.ForAll(Arb.From(Gen.Constant(0)), _ => true.Label("skipped: no PostgreSQL container"));
        }

        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var outcome = RunScenarioAsync(scenario).GetAwaiter().GetResult();

            // Requirement 6.1: the outbox row shares the state change's transaction, so nothing is
            // visible on another connection until that transaction commits.
            var isolatedBeforeOutcome =
                outcome.OutboxRowsVisibleBeforeOutcome == 0 &&
                outcome.OrgRowsVisibleBeforeOutcome == 0;

            var holds = scenario.Commit
                // Committed: exactly the enqueued events persisted, alongside every state change,
                // each with a database-assigned sequence and pending status (Requirement 6.1).
                ? isolatedBeforeOutcome &&
                  outcome.PersistedOutboxRows == outcome.EnqueuedEventCount &&
                  outcome.PersistedOrgRows == outcome.StateChangeCount &&
                  outcome.AllSequencesAssigned &&
                  outcome.AllPending
                // Rolled back: no outbox row and no state change survive (Requirement 6.2).
                : isolatedBeforeOutcome &&
                  outcome.PersistedOutboxRows == 0 &&
                  outcome.PersistedOrgRows == 0;

            return holds
                .Label(
                    $"outcome={(scenario.Commit ? "commit" : "rollback")} " +
                    $"ops={scenario.Ops.Count} " +
                    $"eventsPerOp=[{string.Join(",", scenario.Ops.Select(o => o.EventCount))}] " +
                    $"flushes=[{string.Join(",", scenario.Ops.Select(o => o.SaveAfterOp ? "save" : "batch"))}] " +
                    $"enqueued={outcome.EnqueuedEventCount} stateChanges={outcome.StateChangeCount} " +
                    $"persistedOutbox={outcome.PersistedOutboxRows} persistedOrgs={outcome.PersistedOrgRows} " +
                    $"visibleBeforeOutcome=(outbox {outcome.OutboxRowsVisibleBeforeOutcome}, " +
                    $"orgs {outcome.OrgRowsVisibleBeforeOutcome}) " +
                    $"sequencesAssigned={outcome.AllSequencesAssigned} allPending={outcome.AllPending}")
                .Classify(scenario.Commit, "committed")
                .Classify(!scenario.Commit, "rolled back")
                .Classify(scenario.Ops.Any(o => o.SaveAfterOp), "multiple flushes in one transaction")
                .Classify(scenario.Ops.Any(o => o.EventCount > 1), "multiple events per state change")
                .Classify(scenario.Ops.Any(o => o.EventCount == 0), "state change without an event");
        });
    }

    /// <summary>
    /// Always-running diagnostic recording whether the container-backed assertions above actually
    /// executed, so a green suite is never mistaken for full coverage.
    /// </summary>
    [Fact]
    public void ContainerAvailability_IsReported()
    {
        _output.WriteLine(_postgres.Available
            ? "PostgreSQL container available - outbox atomicity assertions executed against a real database."
            : $"PostgreSQL container NOT available - outbox atomicity assertions were skipped. {SkipMessage}");

        // The fixture must always reach a decided state: either running, or skipped with a reason.
        Assert.True(_postgres.Available || _postgres.SkipReason is not null);
    }

    // ---------------------------------------------------------------------------------------
    // Scenario execution
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Runs one generated scenario end to end: open a transaction, interleave state changes with
    /// <see cref="OutboxWriter.Enqueue"/>, flush where the scenario says to, probe visibility from a
    /// second connection while the transaction is still open, then commit or roll back and re-read
    /// everything from a fresh context.
    /// </summary>
    private async Task<Outcome> RunScenarioAsync(Scenario scenario)
    {
        var orgIds = new List<Guid>();
        var eventIds = new List<Guid>();

        int outboxVisibleBefore;
        int orgsVisibleBefore;

        await using (var db = _postgres.CreateDbContext())
        {
            var writer = new OutboxWriter(db);

            await using var transaction = await db.Database.BeginTransactionAsync();

            foreach (var op in scenario.Ops)
            {
                var org = NewOrganization();
                orgIds.Add(org.Id);
                db.Organizations.Add(org);

                for (var i = 0; i < op.EventCount; i++)
                {
                    var message = OutboxMessage.For(
                        org.Id,
                        EventType,
                        new { org = org.Id, index = i },
                        correlationId: $"corr-{org.Id:N}-{i}");

                    eventIds.Add(message.Id);
                    writer.Enqueue(message);
                }

                if (op.SaveAfterOp)
                {
                    await db.SaveChangesAsync();
                }
            }

            // Flush anything the scenario left batched, so every enqueue is inside the transaction.
            await db.SaveChangesAsync();

            // Requirement 6.1 evidence: a separate connection must not see uncommitted rows.
            // ReadCommitted (PostgreSQL's default) hides them until this transaction commits.
            (outboxVisibleBefore, orgsVisibleBefore) = await CountPersistedAsync(eventIds, orgIds);

            if (scenario.Commit)
            {
                await transaction.CommitAsync();
            }
            else
            {
                await transaction.RollbackAsync();
            }
        }

        var (outboxAfter, orgsAfter) = await CountPersistedAsync(eventIds, orgIds);

        bool allSequencesAssigned;
        bool allPending;

        await using (var verify = _postgres.CreateDbContext())
        {
            var persisted = await verify.OutboxMessages
                .AsNoTracking()
                .Where(m => eventIds.Contains(m.Id))
                .Select(m => new { m.Sequence, m.Status })
                .ToListAsync();

            // Sequence is a GENERATED ALWAYS AS IDENTITY column, so a persisted row always carries a
            // database-assigned positive sequence; an enqueued row is pending until it is drained.
            allSequencesAssigned = persisted.All(m => m.Sequence > 0);
            allPending = persisted.All(m => m.Status == OutboxMessage.StatusPending);
        }

        return new Outcome(
            EnqueuedEventCount: eventIds.Count,
            StateChangeCount: orgIds.Count,
            PersistedOutboxRows: outboxAfter,
            PersistedOrgRows: orgsAfter,
            OutboxRowsVisibleBeforeOutcome: outboxVisibleBefore,
            OrgRowsVisibleBeforeOutcome: orgsVisibleBefore,
            AllSequencesAssigned: allSequencesAssigned,
            AllPending: allPending);
    }

    /// <summary>
    /// Counts the scenario's outbox rows and state-change rows from a fresh context, i.e. a
    /// connection that is not enlisted in the scenario's transaction.
    /// </summary>
    private async Task<(int OutboxRows, int OrgRows)> CountPersistedAsync(
        List<Guid> eventIds,
        List<Guid> orgIds)
    {
        await using var db = _postgres.CreateDbContext();

        var outboxRows = eventIds.Count == 0
            ? 0
            : await db.OutboxMessages.AsNoTracking().CountAsync(m => eventIds.Contains(m.Id));

        var orgRows = orgIds.Count == 0
            ? 0
            : await db.Organizations.AsNoTracking().CountAsync(o => orgIds.Contains(o.Id));

        return (outboxRows, orgRows);
    }

    private static Organization NewOrganization()
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;

        return new Organization
        {
            Id = id,
            Name = $"Outbox Atomicity {id:N}",
            Slug = $"outbox-atomicity-{id:N}",
            CreatedAt = now,
            UpdatedAt = now,
            Require2FA = false
        };
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// One planned operation: a state change plus <paramref name="EventCount"/> enqueued events, and
    /// whether the unit of work is flushed immediately or batched into a later <c>SaveChanges</c>.
    /// </summary>
    private sealed record PlannedOp(int EventCount, bool SaveAfterOp);

    /// <summary>A whole scenario: the operations performed in one transaction, and its outcome.</summary>
    private sealed record Scenario(IReadOnlyList<PlannedOp> Ops, bool Commit);

    private static Gen<Scenario> ScenarioGen() =>
        from opCount in Gen.Choose(1, 5)
        // The first operation always enqueues at least one event, so every scenario exercises the
        // pairing of a state change with an outbox write.
        from firstEventCount in Gen.Choose(1, 3)
        from tailEventCounts in Gen.ArrayOf(Gen.Choose(0, 3), opCount - 1)
        from saveFlags in Gen.ArrayOf(ArbMap.Default.GeneratorFor<bool>(), opCount)
        from commit in ArbMap.Default.GeneratorFor<bool>()
        select BuildScenario(firstEventCount, tailEventCounts, saveFlags, commit);

    private static Scenario BuildScenario(
        int firstEventCount,
        int[] tailEventCounts,
        bool[] saveFlags,
        bool commit)
    {
        var eventCounts = new int[tailEventCounts.Length + 1];
        eventCounts[0] = firstEventCount;
        Array.Copy(tailEventCounts, 0, eventCounts, 1, tailEventCounts.Length);

        var ops = eventCounts
            .Select((count, i) => new PlannedOp(count, saveFlags[i]))
            .ToArray();

        return new Scenario(ops, commit);
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>Observed result of running one scenario.</summary>
    private sealed record Outcome(
        int EnqueuedEventCount,
        int StateChangeCount,
        int PersistedOutboxRows,
        int PersistedOrgRows,
        int OutboxRowsVisibleBeforeOutcome,
        int OrgRowsVisibleBeforeOutcome,
        bool AllSequencesAssigned,
        bool AllPending);

    private string SkipMessage =>
        $"Skipped: {_postgres.SkipReason ?? "no PostgreSQL container is available."} " +
        $"Start Docker (and leave {PostgresContainerFixture.SkipVariable} unset) to exercise the " +
        "outbox transactional-atomicity assertions against a real database.";
}
