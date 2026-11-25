using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace TerraformValidation.Infrastructure.Lsp;

/// <summary>
/// Default <see cref="ILspProcessLauncher"/> that spawns the host-installed <c>terraform-ls</c>
/// binary (expected on PATH) in language-server mode (<c>terraform-ls serve</c>) with its working
/// directory set to the workspace directory.
/// </summary>
public sealed class TerraformLsProcessLauncher : ILspProcessLauncher
{
    private const string Executable = "terraform-ls";

    private readonly ILogger<TerraformLsProcessLauncher> _logger;

    public TerraformLsProcessLauncher(ILogger<TerraformLsProcessLauncher> logger)
    {
        _logger = logger;
    }

    public ILspProcessHandle Launch(string workspaceDir)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = Executable,
                WorkingDirectory = workspaceDir,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
            EnableRaisingEvents = true,
        };
        // LSP over stdio: `terraform-ls serve` reads JSON-RPC on stdin and writes on stdout.
        process.StartInfo.ArgumentList.Add("serve");

        _logger.LogInformation("Starting terraform-ls rooted at {WorkspaceDir}", workspaceDir);
        process.Start();

        // Drain stderr so the process never blocks on a full pipe; surface it as diagnostics.
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                _logger.LogDebug("terraform-ls: {Message}", e.Data);
        };
        process.BeginErrorReadLine();

        return new ProcessHandle(process, _logger);
    }

    private sealed class ProcessHandle : ILspProcessHandle
    {
        private readonly Process _process;
        private readonly ILogger _logger;
        private int _killed;

        public ProcessHandle(Process process, ILogger logger)
        {
            _process = process;
            _logger = logger;
            _process.Exited += OnExited;
            // Guard against a race where the process exits before the handler is attached.
            if (_process.HasExited)
                OnExited(this, EventArgs.Empty);
        }

        public Stream Input => _process.StandardInput.BaseStream;

        public Stream Output => _process.StandardOutput.BaseStream;

        public bool HasExited
        {
            get
            {
                try { return _process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }

        public event EventHandler? Exited;

        public void Kill()
        {
            if (Interlocked.Exchange(ref _killed, 1) != 0)
                return;
            try
            {
                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to kill terraform-ls process");
            }
        }

        private void OnExited(object? sender, EventArgs e) => Exited?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            Kill();
            try { _process.Exited -= OnExited; } catch { /* ignore */ }
            _process.Dispose();
        }
    }
}
