using FsCheck;
using FsCheck.Fluent;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 5: Dead-letter after retry budget
///
/// For any outbox message and any sequence of failure reasons, repeated
/// <see cref="OutboxDrainer.ApplyFailureAsync"/> calls keep the message pending (with an updated
/// <c>next_retry_at</c>) for as long as its retry count stays within
/// <see cref="AuditExportBackgroundService.MaxRetries"/>, and exactly once the retry count exceeds
/// the budget the row is moved out of <c>outbox_messages</c> into <c>dead_letter_messages</c>
/// carrying the same stable event id, aggregate id, event type, payload and correlation id, the
/// final retry count, and a non-empty last failure reason — even when the failure arrived without a
/// message. <c>ApplyFailureAsync</c> reports <c>true</c> on exactly that one transition.
///
/// Component under test: <see cref="OutboxDrainer"/> over an EF Core in-memory
/// <see cref="PlatformDbContext"/>, following the example-based
/// <c>TerraformValidation.UnitTests.OutboxDrainerTests</c> construction pattern.
///
/// Validates: Requirements 8.3
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
public class OutboxDeadLetterRetryBudgetPropertyTests
{
    private const int MaxRetries = AuditExportBackgroundService.MaxRetries;

    /// <summary>An outbox message plus the failure reasons it will be subjected to, in order.</summary>
    private sealed record Scenario(
        Guid AggregateId,
        long Sequence,
        string EventType,
        string Payload,
        string? CorrelationId,
        DateTime Now,
        string?[] Reasons);

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 5")]
    public FsCheck.Property RepeatedFailures_DeadLetterExactlyWhenTheRetryBudgetIsExceeded()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            using var db = NewDb();
            var message = OutboxMessage.For(
                scenario.AggregateId,
                scenario.EventType,
                scenario.Payload,
                scenario.CorrelationId);
            message.Sequence = scenario.Sequence;

            db.OutboxMessages.Add(message);
            db.SaveChanges();

            var eventId = message.Id;
            var payload = message.Payload;
            var createdAt = message.CreatedAt;
            var drainer = new OutboxDrainer(db);
            var now = scenario.Now;

            var deadLetterTransitions = new List<int>();

            for (var attempt = 1; attempt <= scenario.Reasons.Length; attempt++)
            {
                var reason = scenario.Reasons[attempt - 1];
                var deadLettered = Await(drainer.ApplyFailureAsync(eventId, reason, now, CancellationToken.None));
                var label = $"attempt={attempt}/{scenario.Reasons.Length} reason={Describe(reason)}";

                if (deadLettered) deadLetterTransitions.Add(attempt);

                if (attempt < MaxRetries + 1)
                {
                    // Retries remain: the message stays pending with the attempt recorded and the
                    // next attempt deferred, and nothing has been dead-lettered yet.
                    Assert.False(deadLettered, $"{label}: reported dead-letter while retries remained");

                    var pending = db.OutboxMessages.Single(m => m.Id == eventId);
                    Assert.Equal(OutboxMessage.StatusPending, pending.Status);
                    Assert.Equal(attempt, pending.RetryCount);
                    Assert.Equal(reason, pending.LastError);
                    Assert.NotNull(pending.NextRetryAt);
                    Assert.True(pending.NextRetryAt > now, $"{label}: next_retry_at was not deferred");
                    Assert.Empty(db.DeadLetterMessages);
                }
                else if (attempt == MaxRetries + 1)
                {
                    // Budget exceeded: the row moves to the dead-letter store, preserving identity,
                    // payload and the last failure reason (Requirement 8.3).
                    Assert.True(deadLettered, $"{label}: did not report the dead-letter transition");
                    Assert.Empty(db.OutboxMessages);

                    var dead = db.DeadLetterMessages.Single();
                    Assert.Equal(eventId, dead.Id);
                    Assert.Equal(scenario.AggregateId, dead.AggregateId);
                    Assert.Equal(scenario.EventType, dead.EventType);
                    Assert.Equal(payload, dead.Payload);
                    Assert.Equal(scenario.CorrelationId, dead.CorrelationId);
                    Assert.Equal(MaxRetries + 1, dead.RetryCount);
                    Assert.Equal(createdAt, dead.CreatedAt);
                    Assert.Equal(now, dead.DeadLetteredAt);

                    // A reason is always recorded, including when the failure had no message.
                    Assert.False(
                        string.IsNullOrWhiteSpace(dead.LastError),
                        $"{label}: dead-letter recorded a blank failure reason");
                    if (!string.IsNullOrWhiteSpace(reason))
                        Assert.Equal(reason, dead.LastError);
                }
                else
                {
                    // Once dead-lettered the row is gone, so further failures are no-ops: the
                    // transition is reported exactly once and no duplicate dead-letter appears.
                    Assert.False(deadLettered, $"{label}: reported a second dead-letter transition");
                    Assert.Empty(db.OutboxMessages);
                    Assert.Single(db.DeadLetterMessages);
                }
            }

            Assert.Equal(new[] { MaxRetries + 1 }, deadLetterTransitions.ToArray());

            return true.ToProperty()
                .Label($"failures={scenario.Reasons.Length} eventType={scenario.EventType} " +
                       $"lastReason={Describe(scenario.Reasons[^1])}")
                .Classify(scenario.Reasons.Length > MaxRetries + 1, "failures after dead-letter")
                .Classify(scenario.Reasons.Any(string.IsNullOrWhiteSpace), "blank reason present");
        });
    }

    // ---------------------------------------------------------------------------------------
    // Construction
    // ---------------------------------------------------------------------------------------

    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"outbox-deadletter-property-{Guid.NewGuid():N}")
            .Options);

    private static T Await<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private static Gen<Scenario> ScenarioGen() =>
        from aggregateId in GuidGen()
        from sequence in Gen.Choose(1, 10_000)
        from eventType in EventTypeGen()
        from payload in PayloadGen()
        from correlationId in Gen.OneOf(Gen.Constant<string?>(null), GuidGen().Select(g => (string?)g.ToString()))
        from now in TimestampGen()
        // At least enough failures to exhaust the budget, sometimes more so the "exactly once"
        // part of the property is exercised against a message that is already gone.
        from failureCount in Gen.Choose(MaxRetries + 1, MaxRetries + 4)
        from reasons in Gen.ArrayOf(ReasonGen(), failureCount)
        select new Scenario(aggregateId, sequence, eventType, payload, correlationId, now, reasons);

    private static Gen<Guid> GuidGen() =>
        Gen.ArrayOf(Gen.Choose(0, 255).Select(b => (byte)b), 16).Select(bytes => new Guid(bytes));

    private static Gen<string> EventTypeGen() =>
        Gen.Elements("run.applied", "run.planned", "audit.entry", "workspace.created", "policy.evaluated");

    /// <summary>JSON payloads of the shape the outbox persists to its <c>jsonb</c> column.</summary>
    private static Gen<string> PayloadGen() =>
        Gen.OneOf(
            Gen.Constant("{}"),
            Gen.Choose(1, 5000).Select(n => $"{{\"seq\":{n}}}"),
            Gen.Choose(1, 64).SelectMany(n =>
                Gen.ArrayOf(Gen.Elements("a", "b", "ø", "密", "🔐", "-", "_"), n)
                   .Select(parts => $"{{\"name\":\"{string.Concat(parts)}\"}}")));

    /// <summary>
    /// Failure reasons the drainer must cope with: absent (null), empty, whitespace-only, and
    /// realistic or arbitrary error text.
    /// </summary>
    private static Gen<string?> ReasonGen() =>
        Gen.Frequency(
            (2, Gen.Constant<string?>(null)),
            (1, Gen.Constant<string?>("")),
            (1, Gen.Elements<string?>(" ", "\t", "\n", "   ")),
            (4, Gen.Elements<string?>(
                "boom",
                "timeout contacting destination",
                "HTTP 503 Service Unavailable",
                "Npgsql.PostgresException: deadlock detected",
                "connection reset by peer")),
            (2, ArbMap.Default.GeneratorFor<string>()
                .Select(s => (string?)Sanitize(s))
                .Where(s => !string.IsNullOrWhiteSpace(s))));

    private static Gen<DateTime> TimestampGen() =>
        Gen.Choose(0, 10 * 365 * 24 * 60).Select(minutes =>
            new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(minutes));

    /// <summary>Drops surrogate code units so generated reasons are valid, storable text.</summary>
    private static string Sanitize(string? raw)
        => raw is null ? string.Empty : new string(raw.Where(c => !char.IsSurrogate(c)).ToArray());

    /// <summary>Renders nulls and control characters so counterexample labels stay readable.</summary>
    private static string Describe(string? value)
    {
        if (value is null) return "<null>";

        const int max = 48;
        var text = value.Length <= max ? value : value[..max];
        var rendered = string.Concat(text.Select(c => char.IsControl(c) ? $"\\u{(int)c:X4}" : c.ToString()));
        return value.Length > max ? $"\"{rendered}...(+{value.Length - max})\"" : $"\"{rendered}\"";
    }
}
