using Microsoft.EntityFrameworkCore;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Tests.Unit.Persistence;

/// <summary>
/// Unit tests for <see cref="ProcessedEventStore"/> (Requirement 7.1). The concurrent-claim
/// guarantee against a real PostgreSQL unique constraint is covered by the at-least-once/idempotency
/// property test; these tests pin the single-claim contract consumers rely on: the first claim for
/// an (event, consumer) pair wins and every redelivery is rejected.
/// </summary>
public class ProcessedEventStoreTests
{
    private static PlatformDbContext NewDb(string name) =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase(name)
            .Options);

    [Fact]
    public async Task TryMarkProcessedAsync_ReturnsTrue_OnFirstClaim()
    {
        using var db = NewDb($"processed-first-{Guid.NewGuid():N}");
        var store = new ProcessedEventStore(db);

        Assert.True(await store.TryMarkProcessedAsync(Guid.NewGuid(), "audit-exporter", CancellationToken.None));
    }

    [Fact]
    public async Task TryMarkProcessedAsync_ReturnsFalse_OnRedelivery()
    {
        using var db = NewDb($"processed-dupe-{Guid.NewGuid():N}");
        var store = new ProcessedEventStore(db);
        var eventId = Guid.NewGuid();

        Assert.True(await store.TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));
        Assert.False(await store.TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));
        Assert.False(await store.TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));

        // Exactly one ledger row regardless of delivery multiplicity.
        Assert.Single(db.ProcessedEvents.AsNoTracking().Where(e => e.EventId == eventId).ToList());
    }

    [Fact]
    public async Task TryMarkProcessedAsync_LedgerIsPerConsumer()
    {
        using var db = NewDb($"processed-consumers-{Guid.NewGuid():N}");
        var store = new ProcessedEventStore(db);
        var eventId = Guid.NewGuid();

        Assert.True(await store.TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));
        // A different consumer has not seen this event yet, so it must still get the claim.
        Assert.True(await store.TryMarkProcessedAsync(eventId, "webhook-dispatcher", CancellationToken.None));
        Assert.False(await store.TryMarkProcessedAsync(eventId, "webhook-dispatcher", CancellationToken.None));
    }

    [Fact]
    public async Task TryMarkProcessedAsync_ClaimSurvivesANewContextOverTheSameStore()
    {
        var name = $"processed-shared-{Guid.NewGuid():N}";
        var eventId = Guid.NewGuid();

        using (var db = NewDb(name))
        {
            Assert.True(await new ProcessedEventStore(db).TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));
        }

        // A second worker with its own context must observe the persisted claim, not re-process.
        using var other = NewDb(name);
        Assert.False(await new ProcessedEventStore(other).TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TryMarkProcessedAsync_Throws_OnBlankConsumer(string consumer)
    {
        using var db = NewDb($"processed-blank-{Guid.NewGuid():N}");
        var store = new ProcessedEventStore(db);

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.TryMarkProcessedAsync(Guid.NewGuid(), consumer, CancellationToken.None));
    }

    [Fact]
    public async Task ReleaseAsync_AllowsTheEventToBeClaimedAgain()
    {
        using var db = NewDb($"processed-release-{Guid.NewGuid():N}");
        var store = new ProcessedEventStore(db);
        var eventId = Guid.NewGuid();

        Assert.True(await store.TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));
        Assert.False(await store.TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));

        // The guarded work failed, so the claim is released and the retry must be able to re-claim.
        await store.ReleaseAsync(eventId, "audit-exporter", CancellationToken.None);

        Assert.True(await store.TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));
    }

    [Fact]
    public async Task ReleaseAsync_LeavesOtherConsumersClaims_Intact()
    {
        using var db = NewDb($"processed-release-scope-{Guid.NewGuid():N}");
        var store = new ProcessedEventStore(db);
        var eventId = Guid.NewGuid();

        Assert.True(await store.TryMarkProcessedAsync(eventId, "audit-exporter", CancellationToken.None));
        Assert.True(await store.TryMarkProcessedAsync(eventId, "webhook-dispatcher", CancellationToken.None));

        await store.ReleaseAsync(eventId, "audit-exporter", CancellationToken.None);

        Assert.False(await store.TryMarkProcessedAsync(eventId, "webhook-dispatcher", CancellationToken.None));
    }

    [Fact]
    public async Task ReleaseAsync_IsNoOp_WhenNoClaimIsHeld()
    {
        using var db = NewDb($"processed-release-missing-{Guid.NewGuid():N}");
        var store = new ProcessedEventStore(db);

        await store.ReleaseAsync(Guid.NewGuid(), "audit-exporter", CancellationToken.None);

        Assert.Empty(db.ProcessedEvents.ToList());
    }

    [Fact]
    public async Task TryMarkProcessedAsync_Throws_OnNullConsumer()
    {
        using var db = NewDb($"processed-null-{Guid.NewGuid():N}");
        var store = new ProcessedEventStore(db);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.TryMarkProcessedAsync(Guid.NewGuid(), null!, CancellationToken.None));
    }
}
