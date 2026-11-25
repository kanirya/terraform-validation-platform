using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Porta.Pty;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Terminal;

/// <summary>
/// A cross-platform pseudo-terminal (PTY) session backed by the <c>Porta.Pty</c>
/// library (ConPTY on Windows, <c>forkpty</c> on Linux/macOS). This is the low-level
/// <see cref="IPtySession"/> implementation: it spawns the configured shell rooted at
/// the resolved workspace directory with a minimized child environment, and provides
/// byte-accurate read/write plus resize.
/// <para>
/// This type intentionally owns <em>only</em> the single-session concern. The per-user
/// concurrency cap, live-session registry, allow-list enforcement, and audit logging are
/// the responsibility of the <c>IPtyProcessManager</c> implementation (task 4.3), which
/// constructs sessions through <see cref="CreateAsync"/>. Keeping that split means the
/// platform/library detail is isolated here while lifecycle policy lives in the manager.
/// </para>
/// </summary>
public sealed class PortaPtySession : IPtySession
{
    private readonly IPtyConnection _connection;
    private readonly ILogger _logger;
    private int _disposed;

    private PortaPtySession(Guid sessionId, IPtyConnection connection, ILogger logger)
    {
        SessionId = sessionId;
        _connection = connection;
        _logger = logger;
        _connection.ProcessExited += OnProcessExited;
    }

    /// <inheritdoc />
    public Guid SessionId { get; }

    /// <inheritdoc />
    public event EventHandler? Exited;

    /// <summary>
    /// Spawns a new shell inside a pseudo-terminal for the given request. The shell is
    /// resolved from <see cref="PtyRequest.Shell"/> when provided, otherwise a
    /// platform-appropriate default is used (<c>pwsh</c>/<c>cmd</c> on Windows,
    /// <c>bash</c>/<c>sh</c> on Unix). The working directory is set to
    /// <see cref="PtyRequest.WorkspaceDir"/> and the child environment is minimized so no
    /// host secrets are inherited.
    /// </summary>
    public static async Task<PortaPtySession> CreateAsync(
        PtyRequest request,
        ILogger logger,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logger);

        // The workspace directory is the confined cwd; the PTY spawn fails if it is
        // missing, so make sure it exists before handing it to the native layer.
        if (!Directory.Exists(request.WorkspaceDir))
        {
            Directory.CreateDirectory(request.WorkspaceDir);
        }

        var shell = ResolveShell(request.Shell);
        var options = new PtyOptions
        {
            Name = "xterm-256color",
            App = shell,
            CommandLine = Array.Empty<string>(),
            Cwd = request.WorkspaceDir,
            Cols = request.Cols > 0 ? request.Cols : 80,
            Rows = request.Rows > 0 ? request.Rows : 24,
            Environment = BuildMinimalEnvironment(request.WorkspaceDir),
        };

        logger.LogInformation(
            "Spawning PTY shell {Shell} in {Cwd} ({Cols}x{Rows}) for user {UserId} workspace {WorkspaceId}",
            shell, request.WorkspaceDir, options.Cols, options.Rows, request.UserId, request.WorkspaceId);

        var connection = await PtyProvider.SpawnAsync(options, ct).ConfigureAwait(false);
        return new PortaPtySession(Guid.NewGuid(), connection, logger);
    }

    /// <inheritdoc />
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _connection.WriterStream.WriteAsync(input, ct).ConfigureAwait(false);
        await _connection.WriterStream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Resize(int cols, int rows)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            _connection.Resize(Math.Max(1, cols), Math.Max(1, rows));
        }
        catch (Exception ex)
        {
            // A resize can race with process exit; treat failures as benign.
            _logger.LogDebug(ex, "Resize failed for PTY session {SessionId}", SessionId);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[4096];
        while (!ct.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await _connection.ReaderStream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The reader stream closes when the shell process exits.
                yield break;
            }

            if (read <= 0)
            {
                yield break;
            }

            // Copy exactly the bytes read into a right-sized buffer so the consumer owns
            // an immutable chunk (the shared buffer is reused on the next iteration).
            var chunk = new byte[read];
            Array.Copy(buffer, chunk, read);
            yield return chunk;
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        _connection.ProcessExited -= OnProcessExited;

        try
        {
            _connection.Kill();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Kill failed while disposing PTY session {SessionId}", SessionId);
        }

        try
        {
            _connection.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Dispose failed for PTY session {SessionId}", SessionId);
        }

        return ValueTask.CompletedTask;
    }

    private void OnProcessExited(object? sender, PtyExitedEventArgs e)
    {
        _logger.LogInformation("PTY session {SessionId} exited with code {ExitCode}", SessionId, e.ExitCode);
        Exited?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Resolves the shell executable to spawn. An explicit, non-empty configured shell is
    /// honored verbatim; otherwise a platform default is chosen.
    /// </summary>
    private static string ResolveShell(string configuredShell)
    {
        if (!string.IsNullOrWhiteSpace(configuredShell))
        {
            return configuredShell;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            var pwsh = FindExecutableOnPath("pwsh.exe");
            if (pwsh is not null)
            {
                return pwsh;
            }

            var comSpec = Environment.GetEnvironmentVariable("ComSpec");
            if (!string.IsNullOrWhiteSpace(comSpec) && File.Exists(comSpec))
            {
                return comSpec;
            }

            return Path.Combine(Environment.SystemDirectory, "cmd.exe");
        }

        // Unix-like platforms.
        foreach (var candidate in new[] { "/bin/bash", "/usr/bin/bash", "/usr/local/bin/bash" })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "/bin/sh";
    }

    /// <summary>
    /// Searches the process <c>PATH</c> for the named executable, returning its full path
    /// or <c>null</c> when it cannot be found.
    /// </summary>
    private static string? FindExecutableOnPath(string fileName)
    {
        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathValue))
        {
            return null;
        }

        foreach (var dir in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim(), fileName);
                if (File.Exists(full))
                {
                    return full;
                }
            }
            catch (ArgumentException)
            {
                // Skip malformed PATH segments.
            }
        }

        return null;
    }

    /// <summary>
    /// Environment variable names or name fragments that carry platform secrets and must
    /// never reach a terminal child process (DB connection strings, KMS/cloud credentials,
    /// API keys, and Sentry/export credentials). The child environment is built from an
    /// allow-list, so these are excluded <em>by construction</em>; this set is the explicit,
    /// auditable denial that backs Requirement 20.1 and guards against a future edit that
    /// adds a secret-bearing variable to the pass-through list. Matching is case-insensitive
    /// and substring-based so that both exact names and provider-prefixed variants are caught.
    /// </summary>
    public static readonly IReadOnlyList<string> DeniedSecretEnvFragments = new[]
    {
        // Database / connection strings and cache credentials.
        "CONNECTIONSTRING", "DATABASE_URL", "POSTGRES", "PGPASSWORD", "PGUSER", "REDIS",
        // Cloud / KMS / key-vault credentials.
        "AWS_", "AZURE_", "GOOGLE_", "GCP_", "KMS", "KEYVAULT", "VAULT",
        // API keys and provider secrets.
        "OPENAI", "ANTHROPIC", "APIKEY", "API_KEY", "SECRET", "TOKEN", "PASSWORD", "PRIVATE_KEY", "CREDENTIAL",
        // Error tracking / audit-export destination credentials.
        "SENTRY", "EXPORT_",
    };

    /// <summary>
    /// Returns <c>true</c> when the environment variable <paramref name="name"/> matches a
    /// known platform-secret fragment and therefore must not be propagated to a child shell.
    /// </summary>
    public static bool IsDeniedSecretEnv(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var fragment in DeniedSecretEnvFragments)
        {
            if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The documented pass-through allow-list: non-secret variables required for a usable
    /// shell (locating binaries, OS runtime, locale). Nothing outside this list plus the
    /// explicit redirections in <see cref="RedirectedEnvNames"/> ever reaches a child
    /// process, which is what makes secret exclusion hold by construction.
    /// </summary>
    internal static string[] PassthroughEnvNames(bool isWindows) => isWindows
        ? new[]
        {
            "PATH", "Path", "PATHEXT", "SystemRoot", "SystemDrive", "windir", "ComSpec",
            "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER",
        }
        : new[]
        {
            "PATH", "LANG", "LC_ALL", "LC_CTYPE",
        };

    /// <summary>
    /// Variables <see cref="BuildMinimalEnvironment"/> sets explicitly rather than inheriting:
    /// the terminal type plus the HOME/TMP redirections that confine shell writes to the
    /// workspace sandbox. Their values never come from the host environment.
    /// </summary>
    internal static string[] RedirectedEnvNames(bool isWindows) => isWindows
        ? new[] { "TERM", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "TEMP", "TMP" }
        : new[] { "TERM", "HOME", "TMPDIR" };

    /// <summary>
    /// Builds a minimized child environment. Instead of inheriting the full host
    /// environment (which may carry cloud credentials and other platform secrets), only a
    /// small allow-list of non-sensitive variables needed for a functioning shell is
    /// copied, and <c>HOME</c>/<c>TMP</c> are redirected inside the workspace sandbox.
    /// Any allow-listed name that nonetheless matches <see cref="IsDeniedSecretEnv"/> is
    /// dropped as defense-in-depth (Requirement 20.1).
    /// </summary>
    internal static IDictionary<string, string> BuildMinimalEnvironment(string workspaceDir)
    {
        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var env = new Dictionary<string, string>(
            isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var key in PassthroughEnvNames(isWindows))
        {
            // Never copy a secret-bearing variable, even if it appears on the pass-through list.
            if (IsDeniedSecretEnv(key))
            {
                continue;
            }

            var value = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(value))
            {
                env[key] = value;
            }
        }

        // A standard terminal type so curses-style programs render correctly.
        env["TERM"] = "xterm-256color";

        // Confine HOME/TMP to the workspace sandbox so shell writes stay inside the
        // workspace rather than touching host home/temp directories.
        if (isWindows)
        {
            env["USERPROFILE"] = workspaceDir;
            env["HOMEDRIVE"] = Path.GetPathRoot(workspaceDir) ?? string.Empty;
            env["HOMEPATH"] = workspaceDir;
            env["TEMP"] = workspaceDir;
            env["TMP"] = workspaceDir;
        }
        else
        {
            env["HOME"] = workspaceDir;
            env["TMPDIR"] = workspaceDir;
        }

        return env;
    }
}
