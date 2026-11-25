using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="PtySessionRegistry"/> covering the per-user concurrency cap
/// (Requirement 4.7), leak-free removal on session exit, the idle-sweep view consumed by the
/// reaper (Requirement 4.8), and the pure command allow-list decision function
/// (Requirement 4.6). A fake <see cref="IPtySession"/> and a controllable time provider are
/// used so the tests never spawn a real shell nor wait on wall-clock time.
/// </summary>
public sealed class PtySessionRegistryTests
{
    // ---- Concurrency counting + leak-free lifecycle (Req 4.7) ----------------------------

    [Fact]
    public void ActiveSessionCount_is_scoped_per_user()
    {
        var registry = new PtySessionRegistry(new FakeTimeProvider());
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();

        registry.Register(new FakePtySession(), userA, Guid.NewGuid(), maxConcurrentPerUser: 5);
        registry.Register(new FakePtySession(), userA, Guid.NewGuid(), maxConcurrentPerUser: 5);
        registry.Register(new FakePtySession(), userB, Guid.NewGuid(), maxConcurrentPerUser: 5);

        Assert.Equal(2, registry.ActiveSessionCount(userA));
        Assert.Equal(1, registry.ActiveSessionCount(userB));
        Assert.Equal(0, registry.ActiveSessionCount(Guid.NewGuid()));
    }

    [Fact]
    public void Register_rejects_when_user_is_at_the_cap()
    {
        var registry = new PtySessionRegistry(new FakeTimeProvider());
        var user = Guid.NewGuid();

        registry.Register(new FakePtySession(), user, Guid.NewGuid(), maxConcurrentPerUser: 2);
        registry.Register(new FakePtySession(), user, Guid.NewGuid(), maxConcurrentPerUser: 2);

        var ex = Assert.Throws<PtySessionLimitExceededException>(
            () => registry.Register(new FakePtySession(), user, Guid.NewGuid(), maxConcurrentPerUser: 2));
        Assert.Equal(user, ex.UserId);
        Assert.Equal(2, ex.MaxConcurrentPerUser);
    }

    [Fact]
    public void Remove_frees_a_slot_so_the_count_returns_to_zero()
    {
        var registry = new PtySessionRegistry(new FakeTimeProvider());
        var user = Guid.NewGuid();
        var session = new FakePtySession();

        var live = registry.Register(session, user, Guid.NewGuid(), maxConcurrentPerUser: 1);
        Assert.Equal(1, registry.ActiveSessionCount(user));

        Assert.True(registry.Remove(live.SessionId));
        Assert.Equal(0, registry.ActiveSessionCount(user));

        // Idempotent: removing again is a harmless no-op.
        Assert.False(registry.Remove(live.SessionId));

        // The slot is reusable after removal.
        registry.Register(new FakePtySession(), user, Guid.NewGuid(), maxConcurrentPerUser: 1);
        Assert.Equal(1, registry.ActiveSessionCount(user));
    }

    // ---- Idle-sweep view for the reaper (Req 4.8) ----------------------------------------

    [Fact]
    public void GetLiveSessions_exposes_creation_and_activity_timestamps()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var registry = new PtySessionRegistry(time);
        var session = new FakePtySession();

        var live = registry.Register(session, Guid.NewGuid(), Guid.NewGuid(), maxConcurrentPerUser: 3);
        Assert.Equal(time.GetUtcNow(), live.CreatedUtc);
        Assert.Equal(time.GetUtcNow(), live.LastActivityUtc);

        // Advancing the clock and touching the session moves LastActivityUtc forward while
        // CreatedUtc stays fixed — this is what the reaper reads to compute idle duration.
        time.Advance(TimeSpan.FromMinutes(10));
        registry.Touch(session.SessionId);

        var snapshot = registry.GetLiveSessions();
        var entry = Assert.Single(snapshot);
        Assert.Equal(session.SessionId, entry.SessionId);
        Assert.Equal(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), entry.CreatedUtc);
        Assert.Equal(new DateTimeOffset(2024, 1, 1, 0, 10, 0, TimeSpan.Zero), entry.LastActivityUtc);
        Assert.Same(session, entry.Session);
    }

    [Fact]
    public void GetLiveSessions_returns_an_isolated_snapshot()
    {
        var registry = new PtySessionRegistry(new FakeTimeProvider());
        registry.Register(new FakePtySession(), Guid.NewGuid(), Guid.NewGuid(), maxConcurrentPerUser: 3);

        var first = registry.GetLiveSessions();
        registry.Register(new FakePtySession(), Guid.NewGuid(), Guid.NewGuid(), maxConcurrentPerUser: 3);

        // The earlier snapshot is a copy and must not observe the later registration.
        Assert.Single(first);
        Assert.Equal(2, registry.GetLiveSessions().Count);
    }

    [Fact]
    public void Touch_on_unknown_session_is_a_no_op()
    {
        var registry = new PtySessionRegistry(new FakeTimeProvider());
        registry.Touch(Guid.NewGuid()); // must not throw
        Assert.Empty(registry.GetLiveSessions());
    }

    // ---- Allow-list decision function (Req 4.6) ------------------------------------------

    [Fact]
    public void Null_allow_list_means_no_restriction()
    {
        Assert.True(PtySessionRegistry.IsCommandAllowed(null, "rm -rf /"));
        Assert.True(PtySessionRegistry.IsCommandAllowed(null, "terraform apply"));
    }

    [Fact]
    public void Empty_allow_list_means_no_restriction()
    {
        Assert.True(PtySessionRegistry.IsCommandAllowed(Array.Empty<string>(), "rm -rf /"));
        Assert.True(PtySessionRegistry.IsCommandAllowed(Array.Empty<string>(), "terraform apply"));
    }

    [Theory]
    [InlineData("terraform plan", true)]
    [InlineData("terraform", true)]
    [InlineData("git status", true)]
    [InlineData("rm -rf /", false)]
    [InlineData("bash -c 'terraform apply'", false)]
    public void Allow_list_permits_iff_base_program_is_a_member(string commandLine, bool expected)
    {
        var allowList = new[] { "terraform", "git" };
        Assert.Equal(expected, PtySessionRegistry.IsCommandAllowed(allowList, commandLine));
    }

    [Theory]
    [InlineData("terraform.exe plan")]              // extension on the command side
    [InlineData("/usr/local/bin/terraform apply")]  // absolute unix path
    [InlineData("C:\\tools\\terraform.exe version")] // windows path + extension
    [InlineData("\"C:\\Program Files\\terraform.exe\" plan")] // quoted path with spaces
    public void Allow_list_matches_base_program_ignoring_path_and_extension(string commandLine)
    {
        var allowList = new[] { "terraform" };
        Assert.True(PtySessionRegistry.IsCommandAllowed(allowList, commandLine));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_command_is_rejected_when_a_restriction_is_in_effect(string commandLine)
    {
        Assert.False(PtySessionRegistry.IsCommandAllowed(new[] { "terraform" }, commandLine));
    }

    [Fact]
    public void ExtractBaseProgram_handles_quotes_paths_and_whitespace()
    {
        Assert.Equal("terraform plan".Split(' ')[0], PtySessionRegistry.ExtractBaseProgram("terraform plan"));
        Assert.Equal("C:\\Program Files\\tf.exe", PtySessionRegistry.ExtractBaseProgram("\"C:\\Program Files\\tf.exe\" apply"));
        Assert.Null(PtySessionRegistry.ExtractBaseProgram("   "));
        Assert.Null(PtySessionRegistry.ExtractBaseProgram(null));
    }

    /// <summary>A no-op <see cref="IPtySession"/> used purely for registry bookkeeping tests.</summary>
    private sealed class FakePtySession : IPtySession
    {
        public Guid SessionId { get; } = Guid.NewGuid();

#pragma warning disable CS0067 // Exited is never raised in these registry-only tests.
        public event EventHandler? Exited;
#pragma warning restore CS0067

        public ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct) => ValueTask.CompletedTask;

        public void Resize(int cols, int rows) { }

        public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAllAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>A minimal controllable <see cref="TimeProvider"/> for deterministic timestamps.</summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider() : this(DateTimeOffset.UnixEpoch) { }

        public FakeTimeProvider(DateTimeOffset start) => _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
