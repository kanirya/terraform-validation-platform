using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Lsp;

/// <summary>
/// Per-workspace <c>terraform-ls</c> process registry implementing <see cref="ILspProcessManager"/>.
/// <para>
/// The first attach for a workspace starts a language server rooted at the workspace directory;
/// subsequent attaches reuse the running instance and increment a reference count so multiple
/// editor sessions share one process. When the last consumer detaches, an idle-shutdown timer is
/// scheduled (using <see cref="LspRuntimeConfig.IdleTimeoutSeconds"/>); if no new attach arrives
/// before it fires, the process is terminated. Process exit is detected so the next attach starts
/// a fresh instance, bounded by <see cref="LspRuntimeConfig.MaxRestartsPerMinute"/> to prevent
/// crash loops.
/// </para>
/// </summary>
public sealed class TerraformLsProcessManager : ILspProcessManager, IAsyncDisposable
{
    private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(1);

    private readonly ILspProcessLauncher _launcher;
    private readonly ILogger<TerraformLsProcessManager> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _idleTimeout;
    private readonly int _maxRestartsPerMinute;

    private readonly object _gate = new();
    private readonly Dictionary<Guid, WorkspaceEntry> _entries = new();
    private bool _disposed;

    public TerraformLsProcessManager(
        ILspProcessLauncher launcher,
        IOptions<LspRuntimeConfig> config,
        ILogger<TerraformLsProcessManager> logger,
        TimeProvider? timeProvider = null)
    {
        _launcher = launcher;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;

        var cfg = config.Value;
        _idleTimeout = TimeSpan.FromSeconds(Math.Max(1, cfg.IdleTimeoutSeconds));
        _maxRestartsPerMinute = Math.Max(1, cfg.MaxRestartsPerMinute);
    }

    public Task<ILspSession> AttachAsync(Guid workspaceId, string workspaceDir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_entries.TryGetValue(workspaceId, out var entry))
            {
                entry = new WorkspaceEntry(workspaceId, workspaceDir);
                _entries[workspaceId] = entry;
            }

            EnsureProcessStarted(entry);
            CancelIdleShutdown(entry);
            entry.RefCount++;

            _logger.LogDebug(
                "Attached to terraform-ls for workspace {WorkspaceId} (refCount={RefCount})",
                workspaceId, entry.RefCount);

            return Task.FromResult<ILspSession>(new LspSession(this, entry));
        }
    }

    // Requires _gate held.
    private void EnsureProcessStarted(WorkspaceEntry entry)
    {
        if (entry.Handle is { } handle && !handle.HasExited)
            return;

        // Process is absent or has exited: start a fresh one under the bounded restart policy.
        if (entry.Handle is not null)
        {
            DetachHandle(entry);
            _logger.LogWarning("terraform-ls for workspace {WorkspaceId} was not running; restarting", entry.Id);
        }

        PruneRestartWindow(entry);
        if (entry.RestartTimestamps.Count >= _maxRestartsPerMinute)
        {
            throw new InvalidOperationException(
                $"terraform-ls restart limit exceeded for workspace {entry.Id} " +
                $"({_maxRestartsPerMinute} starts within {RestartWindow.TotalSeconds:0}s).");
        }

        entry.RestartTimestamps.Enqueue(_timeProvider.GetUtcNow());
        var newHandle = _launcher.Launch(entry.WorkspaceDir);
        entry.Handle = newHandle;
        // Capture the specific handle so a delayed exit event from a prior process is ignored.
        newHandle.Exited += (_, _) => OnProcessExited(entry, newHandle);
    }

    // Requires _gate held.
    private void PruneRestartWindow(WorkspaceEntry entry)
    {
        var cutoff = _timeProvider.GetUtcNow() - RestartWindow;
        while (entry.RestartTimestamps.Count > 0 && entry.RestartTimestamps.Peek() < cutoff)
            entry.RestartTimestamps.Dequeue();
    }

    private void OnProcessExited(WorkspaceEntry entry, ILspProcessHandle handle)
    {
        lock (_gate)
        {
            // Ignore stale exit events from a handle we've already replaced.
            if (!ReferenceEquals(entry.Handle, handle))
                return;

            _logger.LogWarning("terraform-ls for workspace {WorkspaceId} exited unexpectedly", entry.Id);
            DetachHandle(entry);
            // Leave the entry in place: the next AttachAsync will start a fresh process.
        }
    }

    // Requires _gate held.
    private static void DetachHandle(WorkspaceEntry entry)
    {
        if (entry.Handle is { } handle)
        {
            try { handle.Dispose(); } catch { /* best-effort */ }
            entry.Handle = null;
        }
    }

    private void Detach(WorkspaceEntry entry)
    {
        lock (_gate)
        {
            if (entry.RefCount == 0)
                return;

            entry.RefCount--;
            _logger.LogDebug(
                "Detached from terraform-ls for workspace {WorkspaceId} (refCount={RefCount})",
                entry.Id, entry.RefCount);

            if (entry.RefCount == 0)
                ScheduleIdleShutdown(entry);
        }
    }

    // Requires _gate held.
    private void ScheduleIdleShutdown(WorkspaceEntry entry)
    {
        CancelIdleShutdown(entry);
        entry.IdleTimer = _timeProvider.CreateTimer(
            static state =>
            {
                var (manager, entry) = ((TerraformLsProcessManager, WorkspaceEntry))state!;
                manager.OnIdleTimeout(entry);
            },
            (this, entry),
            _idleTimeout,
            Timeout.InfiniteTimeSpan);

        _logger.LogDebug(
            "Scheduled idle shutdown for workspace {WorkspaceId} in {Seconds}s",
            entry.Id, _idleTimeout.TotalSeconds);
    }

    // Requires _gate held.
    private static void CancelIdleShutdown(WorkspaceEntry entry)
    {
        if (entry.IdleTimer is { } timer)
        {
            timer.Dispose();
            entry.IdleTimer = null;
        }
    }

    private void OnIdleTimeout(WorkspaceEntry entry)
    {
        lock (_gate)
        {
            // A new attach may have arrived after the timer was scheduled.
            if (entry.RefCount > 0)
                return;

            CancelIdleShutdown(entry);
            DetachHandle(entry);
            _entries.Remove(entry.Id);
            _logger.LogInformation("Idle terraform-ls for workspace {WorkspaceId} shut down", entry.Id);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return ValueTask.CompletedTask;
            _disposed = true;

            foreach (var entry in _entries.Values)
            {
                CancelIdleShutdown(entry);
                DetachHandle(entry);
            }
            _entries.Clear();
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Mutable per-workspace registry record. All fields are guarded by the manager's gate.</summary>
    private sealed class WorkspaceEntry(Guid id, string workspaceDir)
    {
        public Guid Id { get; } = id;
        public string WorkspaceDir { get; } = workspaceDir;
        public ILspProcessHandle? Handle { get; set; }
        public int RefCount { get; set; }
        public ITimer? IdleTimer { get; set; }
        public Queue<DateTimeOffset> RestartTimestamps { get; } = new();
    }

    /// <summary>
    /// Reference-counted handle returned from <see cref="AttachAsync"/>. Exposes the shared process
    /// stdio for JSON-RPC relay and decrements the reference count on detach/dispose.
    /// </summary>
    private sealed class LspSession(TerraformLsProcessManager manager, WorkspaceEntry entry) : ILspSession
    {
        private int _detached;

        public Stream Input =>
            entry.Handle?.Input ?? throw new InvalidOperationException("terraform-ls process is not running.");

        public Stream Output =>
            entry.Handle?.Output ?? throw new InvalidOperationException("terraform-ls process is not running.");

        public void Detach()
        {
            if (Interlocked.Exchange(ref _detached, 1) != 0)
                return;
            manager.Detach(entry);
        }

        public ValueTask DisposeAsync()
        {
            Detach();
            return ValueTask.CompletedTask;
        }
    }
}
