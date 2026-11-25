using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Lsp;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="TerraformLsProcessManager"/> covering the reference-counting,
/// idle-shutdown, crash-detection, and bounded-restart lifecycle logic. A fake process launcher
/// and a controllable time provider are used so the tests never spawn a real terraform-ls process
/// and never wait on wall-clock time.
///
/// Requirements: 1.3 (start-or-attach a terraform-ls process rooted at the workspace directory,
/// shared across sessions, with idle shutdown and a bounded restart policy).
/// </summary>
public sealed class TerraformLsProcessManagerTests
{
    private const int IdleTimeoutSeconds = 30;

    [Fact]
    public async Task First_attach_launches_process_rooted_at_workspace_dir()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out _);
        var workspaceId = Guid.NewGuid();

        await using var session = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);

        Assert.Equal(1, launcher.LaunchCount);
        Assert.Equal("/ws/alpha", launcher.Handles[0].WorkspaceDir);
        Assert.Same(launcher.Handles[0].Input, session.Input);
        Assert.Same(launcher.Handles[0].Output, session.Output);
    }

    [Fact]
    public async Task Multiple_attaches_to_same_workspace_share_one_process()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out _);
        var workspaceId = Guid.NewGuid();

        await using var s1 = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        await using var s2 = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        await using var s3 = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);

        // Reference-counted: only one process regardless of the number of editor sessions.
        Assert.Equal(1, launcher.LaunchCount);
        Assert.Same(s1.Output, s2.Output);
        Assert.Same(s2.Output, s3.Output);
    }

    [Fact]
    public async Task Different_workspaces_get_separate_processes()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out _);

        await using var a = await manager.AttachAsync(Guid.NewGuid(), "/ws/alpha", CancellationToken.None);
        await using var b = await manager.AttachAsync(Guid.NewGuid(), "/ws/beta", CancellationToken.None);

        Assert.Equal(2, launcher.LaunchCount);
    }

    [Fact]
    public async Task Detach_below_zero_does_not_shut_down_shared_process()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out var time);
        var workspaceId = Guid.NewGuid();

        var s1 = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        var s2 = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);

        // One consumer detaches; a live consumer remains so no idle shutdown is scheduled.
        s1.Detach();
        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds * 2));

        Assert.False(launcher.Handles[0].Disposed);

        // A subsequent attach still reuses the same running process.
        await using var s3 = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        Assert.Equal(1, launcher.LaunchCount);

        s2.Detach();
        s3.Detach();
    }

    [Fact]
    public async Task Last_detach_schedules_idle_shutdown_after_timeout()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out var time);
        var workspaceId = Guid.NewGuid();

        var session = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        session.Detach();

        // Before the timeout elapses the process is still alive.
        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds - 1));
        Assert.False(launcher.Handles[0].Disposed);

        // Crossing the idle timeout terminates the shared process.
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.True(launcher.Handles[0].Disposed);

        // A new attach starts a fresh process.
        await using var revived = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        Assert.Equal(2, launcher.LaunchCount);
    }

    [Fact]
    public async Task Reattach_before_timeout_cancels_idle_shutdown()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out var time);
        var workspaceId = Guid.NewGuid();

        var s1 = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        s1.Detach();

        // A new session arrives before the idle timer fires.
        await using var s2 = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(IdleTimeoutSeconds * 2));

        Assert.False(launcher.Handles[0].Disposed);
        Assert.Equal(1, launcher.LaunchCount);
    }

    [Fact]
    public async Task Process_crash_is_detected_and_next_attach_restarts()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out _);
        var workspaceId = Guid.NewGuid();

        await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);

        // Simulate an abnormal terraform-ls exit.
        launcher.Handles[0].SignalExit();
        Assert.True(launcher.Handles[0].Disposed);

        // The next attach observes the dead process and starts a fresh one.
        await using var revived = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        Assert.Equal(2, launcher.LaunchCount);
        Assert.False(launcher.Handles[1].Disposed);
    }

    [Fact]
    public async Task Restart_policy_is_bounded_within_the_window()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out _, maxRestartsPerMinute: 2);
        var workspaceId = Guid.NewGuid();

        // 1st launch.
        await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        launcher.Handles[0].SignalExit();

        // 2nd launch (1st restart).
        await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        launcher.Handles[1].SignalExit();

        // The 3rd start within the window exceeds the cap and is rejected.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None));
        Assert.Equal(2, launcher.LaunchCount);
    }

    [Fact]
    public async Task Restart_budget_recovers_after_the_window_elapses()
    {
        var launcher = new FakeLspProcessLauncher();
        await using var manager = CreateManager(launcher, out var time, maxRestartsPerMinute: 2);
        var workspaceId = Guid.NewGuid();

        await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        launcher.Handles[0].SignalExit();
        await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        launcher.Handles[1].SignalExit();

        // Move past the one-minute restart window so earlier starts age out.
        time.Advance(TimeSpan.FromSeconds(61));

        await using var revived = await manager.AttachAsync(workspaceId, "/ws/alpha", CancellationToken.None);
        Assert.Equal(3, launcher.LaunchCount);
    }

    [Fact]
    public async Task DisposeAsync_terminates_all_running_processes()
    {
        var launcher = new FakeLspProcessLauncher();
        var manager = CreateManager(launcher, out _);

        await manager.AttachAsync(Guid.NewGuid(), "/ws/alpha", CancellationToken.None);
        await manager.AttachAsync(Guid.NewGuid(), "/ws/beta", CancellationToken.None);

        await manager.DisposeAsync();

        Assert.All(launcher.Handles, h => Assert.True(h.Disposed));
    }

    private static TerraformLsProcessManager CreateManager(
        FakeLspProcessLauncher launcher,
        out FakeTimeProvider time,
        int idleTimeoutSeconds = IdleTimeoutSeconds,
        int maxRestartsPerMinute = 5)
    {
        time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var config = Options.Create(new LspRuntimeConfig
        {
            IdleTimeoutSeconds = idleTimeoutSeconds,
            MaxRestartsPerMinute = maxRestartsPerMinute,
        });
        return new TerraformLsProcessManager(
            launcher, config, NullLogger<TerraformLsProcessManager>.Instance, time);
    }

    // --- Test doubles -------------------------------------------------------

    private sealed class FakeLspProcessLauncher : ILspProcessLauncher
    {
        public int LaunchCount { get; private set; }
        public List<FakeProcessHandle> Handles { get; } = new();

        public ILspProcessHandle Launch(string workspaceDir)
        {
            LaunchCount++;
            var handle = new FakeProcessHandle(workspaceDir);
            Handles.Add(handle);
            return handle;
        }
    }

    private sealed class FakeProcessHandle(string workspaceDir) : ILspProcessHandle
    {
        private bool _exited;

        public string WorkspaceDir { get; } = workspaceDir;
        public Stream Input { get; } = new MemoryStream();
        public Stream Output { get; } = new MemoryStream();
        public bool HasExited => _exited;
        public bool Disposed { get; private set; }

        public event EventHandler? Exited;

        /// <summary>Simulates an abnormal process exit, raising <see cref="Exited"/>.</summary>
        public void SignalExit()
        {
            if (_exited) return;
            _exited = true;
            Exited?.Invoke(this, EventArgs.Empty);
        }

        public void Kill() => _exited = true;

        public void Dispose()
        {
            Disposed = true;
            _exited = true;
        }
    }

    /// <summary>
    /// Minimal controllable <see cref="TimeProvider"/> supporting one-shot timers created via
    /// <see cref="CreateTimer"/>. Advancing the clock fires any timers whose due time has passed.
    /// </summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<FakeTimer> _timers = new();
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset start) => _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state, dueTime);
            lock (_sync) _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            _now += delta;
            FakeTimer[] snapshot;
            lock (_sync) snapshot = _timers.ToArray();
            foreach (var timer in snapshot)
                timer.MaybeFire(_now);
        }

        internal void Remove(FakeTimer timer)
        {
            lock (_sync) _timers.Remove(timer);
        }

        internal sealed class FakeTimer : ITimer
        {
            private readonly FakeTimeProvider _provider;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private DateTimeOffset? _dueAt;
            private bool _disposed;

            public FakeTimer(FakeTimeProvider provider, TimerCallback callback, object? state, TimeSpan dueTime)
            {
                _provider = provider;
                _callback = callback;
                _state = state;
                Schedule(dueTime);
            }

            private void Schedule(TimeSpan dueTime) =>
                _dueAt = dueTime == Timeout.InfiniteTimeSpan ? null : _provider.GetUtcNow() + dueTime;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (_disposed) return false;
                Schedule(dueTime);
                return true;
            }

            public void MaybeFire(DateTimeOffset now)
            {
                if (_disposed || _dueAt is null || now < _dueAt.Value)
                    return;
                _dueAt = null; // one-shot
                _callback(_state);
            }

            public void Dispose()
            {
                _disposed = true;
                _provider.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
