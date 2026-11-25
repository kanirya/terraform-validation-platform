using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Terminal;

/// <summary>
/// The <see cref="IPtyProcessManager"/> implementation. It owns lifecycle policy for PTY
/// sessions while delegating the actual cross-platform spawn to
/// <see cref="PortaPtySession.CreateAsync"/> and the tracking/counting concerns to the
/// shared <see cref="PtySessionRegistry"/>.
/// <para>
/// On <see cref="CreateAsync"/> it enforces the per-user concurrency cap
/// (<c>TerminalRuntimeConfig.MaxConcurrentPerUser</c>, Requirement 4.7), spawns the shell,
/// and registers the session. It subscribes to the session's <c>Exited</c> event so the
/// registry entry is removed the moment the shell dies — combined with the bridge's
/// dispose-on-disconnect this guarantees the active count returns to zero with no leaks.
/// </para>
/// </summary>
public sealed class PtyProcessManager : IPtyProcessManager
{
    private readonly PtySessionRegistry _registry;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<PtyProcessManager> _logger;
    private readonly IOptionsMonitor<TerminalRuntimeConfig> _config;

    public PtyProcessManager(
        PtySessionRegistry registry,
        IOptionsMonitor<TerminalRuntimeConfig> config,
        ILoggerFactory loggerFactory,
        ILogger<PtyProcessManager> logger)
    {
        _registry = registry;
        _config = config;
        _loggerFactory = loggerFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IPtySession> CreateAsync(PtyRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var cfg = _config.CurrentValue;
        var maxPerUser = Math.Max(1, cfg.MaxConcurrentPerUser);

        // Fast pre-check to avoid spawning a shell we would immediately reject. The
        // registry re-checks atomically at registration time to close the race window.
        if (_registry.ActiveSessionCount(request.UserId) >= maxPerUser)
        {
            throw new PtySessionLimitExceededException(request.UserId, maxPerUser);
        }

        // Apply the configured default shell when the caller did not specify one.
        var effectiveRequest = string.IsNullOrWhiteSpace(request.Shell) &&
                               !string.IsNullOrWhiteSpace(cfg.DefaultShell)
            ? request with { Shell = cfg.DefaultShell }
            : request;

        var session = await PortaPtySession
            .CreateAsync(effectiveRequest, _loggerFactory.CreateLogger<PortaPtySession>(), ct)
            .ConfigureAwait(false);

        try
        {
            _registry.Register(session, request.UserId, request.WorkspaceId, maxPerUser);
        }
        catch
        {
            // Lost the concurrency race (or another registration failure): tear down the
            // shell we just spawned so it does not leak.
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        // Remove from the registry as soon as the shell exits so the per-user count drops.
        session.Exited += OnSessionExited;

        _logger.LogInformation(
            "Created PTY session {SessionId} for user {UserId} in workspace {WorkspaceId} ({ActiveCount} active for user)",
            session.SessionId, request.UserId, request.WorkspaceId, _registry.ActiveSessionCount(request.UserId));

        return session;
    }

    /// <inheritdoc />
    public int ActiveSessionCount(Guid userId) => _registry.ActiveSessionCount(userId);

    private void OnSessionExited(object? sender, EventArgs e)
    {
        if (sender is IPtySession session)
        {
            _registry.Remove(session.SessionId);
            session.Exited -= OnSessionExited;
        }
    }
}
