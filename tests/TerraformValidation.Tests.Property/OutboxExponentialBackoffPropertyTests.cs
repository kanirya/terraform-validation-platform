using FsCheck;
using FsCheck.Fluent;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 4: Exponential backoff schedule
///
/// For any retry number N in 1..MaxRetries, the delay scheduled before that retry equals
/// <c>2^(N-1)</c> seconds (1s, 2s, 4s, 8s, 16s) — matching the existing audit-exporter semantics —
/// and <c>next_retry_at</c> advances by exactly that delay.
///
/// Component under test: <see cref="OutboxDrainer.ApplyFailureAsync"/> over an EF Core InMemory
/// <see cref="PlatformDbContext"/>. Each failure inside the retry budget must leave the message
/// pending with <c>RetryCount == N</c> and <c>NextRetryAt == now + CalculateRetryDelay(N)</c>, and
/// the claim query must not hand the message back before <c>NextRetryAt</c> elapses.
///
/// The scheduled delay is asserted against
/// <see cref="AuditExportBackgroundService.CalculateRetryDelay"/> (the single source of truth shared
/// with the audit exporter) rather than a hardcoded table; the concrete documented 1/2/4/8/16
/// sequence is pinned separately by
/// <see cref="DocumentedBackoffSchedule_Is_1_2_4_8_16_Seconds"/>.
///
/// Validates: Requirements 8.1, 8.2
/// </summary>
public class OutboxExponentialBackoffPropertyTests
{
    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 4")]
    public FsCheck.Property ApplyFailure_DefersEachRetryByExactlyTheExponentialBackoffDelay()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var (start, failureCount, gaps, error) = scenario;

            using var db = NewDb();
            var message = Pending(Guid.NewGuid(), sequence: 1);
            db.OutboxMessages.Add(message);
            db.SaveChanges();

            var drainer = new OutboxDrainer(db);
            var now = start;

            for (var retryNumber = 1; retryNumber <= failureCount; retryNumber++)
            {
                var deadLettered = Await(drainer.ApplyFailureAsync(message.Id, error, now, CancellationToken.None));

                // Requirement 8.2: attempts remain, so the message stays pending rather than
                // being dead-lettered.
                Assert.False(deadLettered);

                var stored = db.OutboxMessages.Single(m => m.Id == message.Id);
                Assert.Equal(OutboxMessage.StatusPending, stored.Status);
                Assert.Equal(retryNumber, stored.RetryCount);
                Assert.Equal(error, stored.LastError);

                // Requirement 8.1: the delay before retry N is exactly the shared exponential
                // backoff delay, and NextRetryAt advances from *this* failure's clock by exactly
                // that amount.
                var expectedDelay = AuditExportBackgroundService.CalculateRetryDelay(retryNumber);
                var nextRetryAt = Assert.IsType<DateTime>(stored.NextRetryAt);
                Assert.Equal(now + expectedDelay, nextRetryAt);
                Assert.Equal(expectedDelay, nextRetryAt - now);

                // Requirement 8.2: the message is not claimable before the scheduled interval has
                // elapsed — neither at the moment of failure nor a tick before the deadline — and
                // becomes claimable exactly at NextRetryAt.
                Assert.Empty(Await(drainer.ClaimPendingAsync(10, now, CancellationToken.None)));
                Assert.Empty(Await(drainer.ClaimPendingAsync(10, nextRetryAt.AddTicks(-1), CancellationToken.None)));
                Assert.Equal(
                    new[] { message.Id },
                    Await(drainer.ClaimPendingAsync(10, nextRetryAt, CancellationToken.None)).Select(m => m.Id).ToArray());

                // The next failure happens at or after the scheduled retry time.
                now = nextRetryAt.AddSeconds(gaps[retryNumber - 1]);
            }

            // Nothing within the retry budget ever reaches the dead-letter store.
            Assert.Empty(db.DeadLetterMessages);

            return true.ToProperty()
                .Label($"failures={failureCount}, start={start:o}, error={error ?? "<null>"}");
        });
    }

    /// <summary>
    /// Pins the documented concrete schedule the property is quantified over: retries 1 through
    /// <see cref="AuditExportBackgroundService.MaxRetries"/> are deferred by 1s, 2s, 4s, 8s and 16s.
    /// </summary>
    [Fact]
    [Trait(PlatformHardeningTags.TraitName, "Property 4")]
    public void DocumentedBackoffSchedule_Is_1_2_4_8_16_Seconds()
    {
        Assert.Equal(5, AuditExportBackgroundService.MaxRetries);

        double[] documented = [1, 2, 4, 8, 16];
        for (var retryNumber = 1; retryNumber <= documented.Length; retryNumber++)
        {
            Assert.Equal(
                TimeSpan.FromSeconds(documented[retryNumber - 1]),
                AuditExportBackgroundService.CalculateRetryDelay(retryNumber));
        }
    }

    // ---------------------------------------------------------------------------------------
    // Construction
    // ---------------------------------------------------------------------------------------

    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"outbox-backoff-{Guid.NewGuid():N}")
            .Options);

    private static OutboxMessage Pending(Guid aggregateId, long sequence)
    {
        var message = OutboxMessage.For(aggregateId, "run.applied", new { seq = sequence });
        message.Sequence = sequence;
        message.NextRetryAt = null;
        return message;
    }

    private static T Await<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private readonly record struct Scenario(DateTime Start, int FailureCount, int[] Gaps, string? Error);

    /// <summary>
    /// A failure sequence that stays inside the retry budget: between 1 and
    /// <see cref="AuditExportBackgroundService.MaxRetries"/> consecutive failures, an arbitrary
    /// starting instant, and the extra delay (beyond the scheduled backoff) before each subsequent
    /// attempt actually happens.
    /// </summary>
    private static Gen<Scenario> ScenarioGen() =>
        Gen.Choose(1, AuditExportBackgroundService.MaxRetries).SelectMany(failureCount =>
            StartTimeGen().SelectMany(start =>
                Gen.ListOf(GapSecondsGen(), failureCount).SelectMany(gaps =>
                    ErrorGen().Select(error =>
                        new Scenario(start, failureCount, gaps.ToArray(), error)))));

    /// <summary>An arbitrary UTC instant the first delivery failure occurs at.</summary>
    private static Gen<DateTime> StartTimeGen() =>
        Gen.Choose(0, 100_000_000).Select(offsetSeconds =>
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(offsetSeconds));

    /// <summary>
    /// Slack between a scheduled retry time and the moment the worker actually retries: zero (the
    /// worker picks the message up the instant it becomes due) up to a full polling interval or
    /// more.
    /// </summary>
    private static Gen<int> GapSecondsGen() => Gen.Choose(0, 600);

    /// <summary>Failure reasons a handler may surface, including none at all.</summary>
    private static Gen<string?> ErrorGen() =>
        Gen.Frequency(
            (4, Gen.Elements<string?>(
                "boom",
                "connection reset by peer",
                "HTTP 503 from destination",
                "timeout after 30s")),
            (1, Gen.Constant<string?>(null)));
}
