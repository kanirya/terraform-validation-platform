using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>Outcome of one external process invocation.</summary>
public sealed record ProcessRunResult(
    int ExitCode,
    string Stdout,
    string Stderr,
    int DurationMs,
    bool TimedOut,
    bool Cancelled,
    bool StdoutTruncated)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut && !Cancelled;
}

/// <summary>
/// Runs CLI tools (terraform, tflint, checkov, git) safely:
/// <list type="bullet">
/// <item>arguments are passed through <see cref="ProcessStartInfo.ArgumentList"/>, so paths with spaces
/// or shell characters are never split or interpreted;</item>
/// <item>stdout and stderr are drained concurrently until the process exits, even after the capture cap
/// is reached, so a chatty process can never block on a full pipe;</item>
/// <item>on timeout or cancellation the whole process tree is killed before returning;</item>
/// <item>processes can be registered under a key (for example a run id) and killed later.</item>
/// </list>
/// </summary>
public static class TerraformProcessRunner
{
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<int, Process>> Tracked = new();

    public const int DefaultMaxStdoutChars = 64 * 1024 * 1024;
    public const int DefaultMaxStderrChars = 4 * 1024 * 1024;

    public static async Task<ProcessRunResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null,
        IEnumerable<string>? removeEnvironment = null,
        int timeoutMs = 300_000,
        string? trackingKey = null,
        int maxStdoutChars = DefaultMaxStdoutChars,
        int maxStderrChars = DefaultMaxStderrChars,
        CancellationToken ct = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true, // closed immediately: tools must never wait for input
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);
        if (removeEnvironment is not null)
            foreach (var key in removeEnvironment)
                startInfo.Environment.Remove(key);
        if (environment is not null)
            foreach (var (key, value) in environment)
                startInfo.Environment[key] = value;

        var stopwatch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = startInfo };
        process.Start();
        try { process.StandardInput.Close(); } catch { /* process may already have exited */ }

        if (trackingKey is not null)
            Tracked.GetOrAdd(trackingKey, _ => new()).TryAdd(process.Id, process);

        var stdout = new CappedBuffer(maxStdoutChars);
        var stderr = new CappedBuffer(maxStderrChars);
        var stdoutTask = DrainAsync(process.StandardOutput, stdout);
        var stderrTask = DrainAsync(process.StandardError, stderr);

        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var timedOut = false;
        var cancelled = false;
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested;
            cancelled = !timedOut;
            Kill(process);
            try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { /* best effort */ }
        }
        finally
        {
            if (trackingKey is not null && Tracked.TryGetValue(trackingKey, out var set))
            {
                set.TryRemove(process.Id, out _);
                if (set.IsEmpty) Tracked.TryRemove(trackingKey, out _);
            }
        }

        // The pipes close when the process (and any child holding them) exits; bound the wait so an
        // orphaned grandchild can never hang the caller.
        await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(TimeSpan.FromSeconds(10)));

        var exitCode = process.HasExited ? process.ExitCode : -1;
        if (timedOut)
            stderr.AppendLine($"[process killed: exceeded timeout of {timeoutMs / 1000}s]");
        else if (cancelled)
            stderr.AppendLine("[process killed: cancelled]");

        return new ProcessRunResult(
            exitCode, stdout.ToString(), stderr.ToString(), (int)stopwatch.ElapsedMilliseconds,
            timedOut, cancelled, stdout.Truncated);
    }

    /// <summary>Kills every process registered under <paramref name="trackingKey"/>. Returns how many were killed.</summary>
    public static int KillTracked(string trackingKey)
    {
        if (!Tracked.TryRemove(trackingKey, out var set)) return 0;
        var count = 0;
        foreach (var process in set.Values)
        {
            Kill(process);
            count++;
        }
        return count;
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch { /* already exited or access denied */ }
    }

    private static async Task DrainAsync(StreamReader reader, CappedBuffer buffer)
    {
        var chunk = new char[8192];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(chunk, 0, chunk.Length)) > 0)
                buffer.Append(chunk, read);
        }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
    }

    private sealed class CappedBuffer
    {
        private readonly StringBuilder _sb = new();
        private readonly int _max;
        private readonly object _gate = new();
        public bool Truncated { get; private set; }

        public CappedBuffer(int max) => _max = max;

        public void Append(char[] chunk, int count)
        {
            lock (_gate)
            {
                var room = _max - _sb.Length;
                if (room <= 0) { Truncated = true; return; }
                if (count > room) { _sb.Append(chunk, 0, room); Truncated = true; }
                else _sb.Append(chunk, 0, count);
            }
        }

        public void AppendLine(string text)
        {
            lock (_gate)
            {
                if (_sb.Length > 0 && _sb[^1] != '\n') _sb.Append('\n');
                _sb.Append(text);
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return Truncated
                    ? _sb + $"\n[output truncated at {_max / (1024 * 1024)} MB]"
                    : _sb.ToString();
            }
        }
    }
}
