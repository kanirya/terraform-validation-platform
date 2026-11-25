using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="ProcessReaperService"/> covering the idle-sweep decision
/// (Requirement 4.8): a live PTY session is disposed and evicted from the registry if and only if
/// the elapsed time since its last activity strictly exceeds the configured idle timeout. A
/// controllable <see cref="TimeProvider"/> and a fake <see cref="IPtySession"/> are used so the
/// tests are deterministic and never spawn a real shell nor wait on wall-clock time.
/// </summary>
public sealed class ProcessReaperServiceTests
{
    private static readonly DateTimeOffset Start = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const int IdleTimeoutSeconds = 60;

    [Fact]
    public async Task Sweep_terminates_session_idle_beyond_the_timeout()
    {
        var time = new FakeTimeProvider(Start);
        var registry = new PtySessionRegistry(time);
        var reaper = CreateReaper(registry, time);

        var session = new FakePtySession();
        var user = Guid.NewGuid();
        registry.Register(session, user, Guid.NewGuid(), maxConcurrentPerUser: 5);

        // Advance past the idle timeout without any activity.
        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds + 1));

        var reaped = await reaper.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(1, reaped);
        Assert.True(session.Disposed);
        Assert.Equal(0, registry.ActiveSessionCount(user));
        Assert.Empty(registry.GetLiveSessions());
    }

    [Fact]
    public async Task Sweep_leaves_session_within_the_idle_window_alive()
    {
        var time = new FakeTimeProvider(Start);
        var registry = new PtySessionRegistry(time);
        var reaper = CreateReaper(registry, time);

        var session = new FakePtySession();
        var user = Guid.NewGuid();
        registry.Register(session, user, Guid.NewGuid(), maxConcurrentPerUser: 5);

        // Advance to just under the timeout.
        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds - 1));

        var reaped = await reaper.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(0, reaped);
        Assert.False(session.Disposed);
        Assert.Equal(1, registry.ActiveSessionCount(user));
    }

    [Fact]
    public async Task Sweep_at_exactly_the_timeout_boundary_does_not_reap()
    {
        // The rule is "strictly exceeds": idle == timeout must remain alive.
        var time = new FakeTimeProvider(Start);
        var registry = new PtySessionRegistry(time);
        var reaper = CreateReaper(registry, time);

        var session = new FakePtySession();
        registry.Register(session, Guid.NewGuid(), Guid.NewGuid(), maxConcurrentPerUser: 5);

        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds));

        var reaped = await reaper.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(0, reaped);
        Assert.False(session.Disposed);
    }

    [Fact]
    public async Task Touch_resets_the_idle_clock_so_an_active_session_is_spared()
    {
        var time = new FakeTimeProvider(Start);
        var registry = new PtySessionRegistry(time);
        var reaper = CreateReaper(registry, time);

        var session = new FakePtySession();
        registry.Register(session, Guid.NewGuid(), Guid.NewGuid(), maxConcurrentPerUser: 5);

        // Almost idle, then activity arrives and resets the clock.
        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds - 1));
        registry.Touch(session.SessionId);

        // Advance again by less than the timeout relative to the touch.
        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds - 1));

        var reaped = await reaper.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(0, reaped);
        Assert.False(session.Disposed);
    }

    [Fact]
    public async Task Sweep_reaps_only_the_idle_sessions_in_a_mixed_set()
    {
        var time = new FakeTimeProvider(Start);
        var registry = new PtySessionRegistry(time);
        var reaper = CreateReaper(registry, time);

        var user = Guid.NewGuid();

        // Idle session: registered at Start, never touched.
        var idle = new FakePtySession();
        registry.Register(idle, user, Guid.NewGuid(), maxConcurrentPerUser: 5);

        // Advance most of the way, then register/touch an "active" session.
        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds - 5));
        var active = new FakePtySession();
        registry.Register(active, user, Guid.NewGuid(), maxConcurrentPerUser: 5);

        // Push the idle one over the edge; the active one is still within its window.
        time.Advance(TimeSpan.FromSeconds(10));

        var reaped = await reaper.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(1, reaped);
        Assert.True(idle.Disposed);
        Assert.False(active.Disposed);

        var remaining = Assert.Single(registry.GetLiveSessions());
        Assert.Equal(active.SessionId, remaining.SessionId);
    }

    [Fact]
    public async Task Sweep_evicts_a_session_even_when_disposal_throws()
    {
        var time = new FakeTimeProvider(Start);
        var registry = new PtySessionRegistry(time);
        var reaper = CreateReaper(registry, time);

        var session = new FakePtySession { ThrowOnDispose = true };
        registry.Register(session, Guid.NewGuid(), Guid.NewGuid(), maxConcurrentPerUser: 5);

        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds + 1));

        var reaped = await reaper.SweepOnceAsync(CancellationToken.None);

        // The failing dispose is swallowed but the session is still evicted so it stops leaking.
        Assert.Equal(1, reaped);
        Assert.Empty(registry.GetLiveSessions());
    }

    [Fact]
    public async Task Sweep_over_an_empty_registry_is_a_no_op()
    {
        var time = new FakeTimeProvider(Start);
        var registry = new PtySessionRegistry(time);
        var reaper = CreateReaper(registry, time);

        var reaped = await reaper.SweepOnceAsync(CancellationToken.None);

        Assert.Equal(0, reaped);
    }

    private static ProcessReaperService CreateReaper(PtySessionRegistry registry, TimeProvider time)
    {
        var config = new StubOptionsMonitor<TerminalRuntimeConfig>(
            new TerminalRuntimeConfig { IdleTimeoutSeconds = IdleTimeoutSeconds });

        return new ProcessReaperService(
            registry,
            config,
            time,
            NullLogger<ProcessReaperService>.Instance);
    }

    /// <summary>A fake <see cref="IPtySession"/> that records disposal for lifecycle assertions.</summary>
    private sealed class FakePtySession : IPtySession
    {
        public Guid SessionId { get; } = Guid.NewGuid();

        public bool Disposed { get; private set; }

        public bool ThrowOnDispose { get; init; }

#pragma warning disable CS0067 // Exited is never raised in these reaper tests.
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

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            if (ThrowOnDispose)
            {
                throw new InvalidOperationException("dispose failed");
            }

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A minimal controllable <see cref="TimeProvider"/> for deterministic timestamps.</summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset start) => _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    /// <summary>A trivial <see cref="IOptionsMonitor{TOptions}"/> returning a fixed value.</summary>
    private sealed class StubOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public StubOptionsMonitor(T value) => CurrentValue = value;

        public T CurrentValue { get; }

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
