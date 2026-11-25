using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 9: Idle Timeout Termination
///
/// For any timeline of client-activity timestamps and any configured idle timeout, a PTY session
/// is terminated iff the elapsed time since its last activity exceeds the timeout; sessions with
/// activity within the timeout window remain alive. The reaper rule is STRICT exceed:
/// idle == timeout stays alive; idle &gt; timeout is reaped.
///
/// Component under test: <see cref="ProcessReaperService.SweepOnceAsync"/> operating over a
/// <see cref="PtySessionRegistry"/> built with a controllable <see cref="TimeProvider"/>.
///
/// The property generates a random idle timeout and, for a set of sessions, a random last-activity
/// offset for each (spanning both within and beyond the timeout window). It stamps each session's
/// last activity by registering it while the controllable clock is set to <c>now - idle</c>, then
/// advances the clock to <c>now</c> and runs a single sweep. An independent oracle
/// (<c>idle &gt; timeout</c>) predicts the outcome per session; the test asserts each session was
/// disposed and evicted iff the oracle says so and survivors remain in the registry.
///
/// Validates: Requirements 4.8
/// </summary>
public class IdleTimeoutTerminationPropertyTests
{
    // A fixed reference epoch, well before the simulated "now", so that (now - idle) never
    // precedes it for any generated idle offset.
    private static readonly DateTimeOffset Epoch = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // The simulated sweep instant: far enough ahead of the epoch that every generated
    // last-activity timestamp (now - idle) stays >= Epoch.
    private static readonly DateTimeOffset Now = Epoch + TimeSpan.FromSeconds(1_000_000);

    /// <summary>A single session's generated idle offset (seconds since its last activity at "now").</summary>
    private sealed record SessionSpec(int IdleSeconds);

    private sealed record Scenario(int TimeoutSeconds, IReadOnlyList<SessionSpec> Sessions);

    private static Gen<Scenario> ScenarioGen() =>
        // Configured idle timeout in seconds (>= 1; the reaper clamps to at least 1).
        Gen.Choose(1, 600).SelectMany(timeout =>
            // Number of concurrent sessions to place in the registry (including the empty case).
            Gen.Choose(0, 8).SelectMany(sessionCount =>
                // Idle offset per session: spans [0, 2*timeout + 2] so values fall both within the
                // window, exactly on the boundary, and strictly beyond it.
                Gen.ListOf(
                        Gen.Choose(0, (2 * timeout) + 2).Select(idle => new SessionSpec(idle)),
                        sessionCount)
                    .Select(sessions => new Scenario(timeout, sessions.ToArray()))));

    [Property(MaxTest = 200)]
    public Property SessionIsReapedIffIdleStrictlyExceedsTimeout()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var time = new FakeTimeProvider(Epoch);
            var registry = new PtySessionRegistry(time);
            var reaper = CreateReaper(registry, time, scenario.TimeoutSeconds);

            var user = Guid.NewGuid();

            // Register each session with its last activity stamped at (Now - idle). Registration
            // records LastActivityUtc as the current clock, so we set the controllable clock to the
            // desired last-activity instant just before registering. Use a generous concurrency cap
            // so registration never trips the per-user limit (unrelated to this property).
            var specs = new List<(SessionSpec Spec, FakePtySession Session)>();
            foreach (var spec in scenario.Sessions)
            {
                time.SetUtcNow(Now - TimeSpan.FromSeconds(spec.IdleSeconds));
                var session = new FakePtySession();
                registry.Register(session, user, Guid.NewGuid(), maxConcurrentPerUser: int.MaxValue);
                specs.Add((spec, session));
            }

            // Advance the clock to the sweep instant and run a single deterministic sweep.
            time.SetUtcNow(Now);
            var reaped = reaper.SweepOnceAsync(CancellationToken.None).GetAwaiter().GetResult();

            // Oracle: a session is reaped iff its idle time strictly exceeds the timeout.
            var expectedReaped = specs.Count(s => s.Spec.IdleSeconds > scenario.TimeoutSeconds);
            if (reaped != expectedReaped)
            {
                return false;
            }

            var liveIds = registry.GetLiveSessions().Select(l => l.SessionId).ToHashSet();

            foreach (var (spec, session) in specs)
            {
                var shouldReap = spec.IdleSeconds > scenario.TimeoutSeconds;

                // Reaped sessions must be disposed and evicted; survivors must be untouched and
                // still tracked in the registry.
                if (session.Disposed != shouldReap)
                {
                    return false;
                }

                if (liveIds.Contains(session.SessionId) == shouldReap)
                {
                    return false;
                }
            }

            return true;
        });
    }

    private static ProcessReaperService CreateReaper(
        PtySessionRegistry registry, TimeProvider time, int idleTimeoutSeconds)
    {
        var config = new StubOptionsMonitor<TerminalRuntimeConfig>(
            new TerminalRuntimeConfig { IdleTimeoutSeconds = idleTimeoutSeconds });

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

#pragma warning disable CS0067 // Exited is never raised in these reaper property tests.
        public event EventHandler? Exited;
#pragma warning restore CS0067

        public ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct) =>
            ValueTask.CompletedTask;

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
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// A controllable <see cref="TimeProvider"/> supporting an absolute set of the current instant
    /// (so a session's last activity can be stamped at any point in the timeline) in addition to
    /// simple advancement.
    /// </summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset start) => _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void SetUtcNow(DateTimeOffset value) => _now = value;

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
