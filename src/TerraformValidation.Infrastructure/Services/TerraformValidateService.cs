using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Default <see cref="ITerraformValidateService"/> implementation. Resolves the confined
/// workspace directory via <see cref="IWorkspacePathResolver"/>, shells out to
/// <c>terraform validate -json</c>, and maps each diagnostic in the JSON output to the exact
/// frontend <c>Diagnostic</c> shape consumed by the editor's Problems panel.
///
/// <para>
/// Behavior (Requirements 19.1, 19.2, 19.4, 19.5):
/// <list type="bullet">
/// <item>When validate runs and reports no problems, an empty diagnostic set is returned
/// (<see cref="ValidateResult.Clean"/>).</item>
/// <item>When validate runs and reports problems, each is mapped to a <see cref="ValidateDiagnostic"/>
/// with 1-based line/column aliasing the Terraform range start.</item>
/// <item>When validate cannot run at all (workspace missing, binary missing, unparseable output),
/// a typed error result is returned (<see cref="ValidateResult.Failed"/>) — never malformed
/// diagnostics.</item>
/// </list>
/// </para>
/// </summary>
public sealed class TerraformValidateService : ITerraformValidateService
{
    private const string TerraformBinary = "terraform";
    private const string DiagnosticSource = "terraform";

    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly IWorkspacePathResolver _pathResolver;
    private readonly ILogger<TerraformValidateService> _logger;

    public TerraformValidateService(
        IWorkspaceRepository workspaceRepo,
        IWorkspacePathResolver pathResolver,
        ILogger<TerraformValidateService> logger)
    {
        _workspaceRepo = workspaceRepo;
        _pathResolver = pathResolver;
        _logger = logger;
    }

    public async Task<ValidateResult> ValidateAsync(Guid workspaceId, CancellationToken ct)
    {
        var workspace = await _workspaceRepo.GetByIdAsync(workspaceId, ct);
        if (workspace is null)
            return ValidateResult.Failed($"Workspace {workspaceId} not found");

        var dir = _pathResolver.ResolveWorkspaceDirectory(workspace.Id, workspace.TerraformDirectoryPath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return ValidateResult.Failed("Workspace directory does not exist; nothing to validate");

        string stdout;
        try
        {
            stdout = await RunValidateAsync(dir, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Win32Exception ex)
        {
            // terraform binary is not installed / not on PATH => validate cannot run.
            _logger.LogWarning(ex, "terraform binary could not be started for workspace {WorkspaceId}", workspaceId);
            return ValidateResult.Failed($"terraform could not be started: {ex.Message}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "terraform validate failed to run for workspace {WorkspaceId}", workspaceId);
            return ValidateResult.Failed($"terraform validate could not run: {ex.Message}");
        }

        return ParseValidateOutput(stdout);
    }

    /// <summary>
    /// Runs <c>terraform validate -json</c> in <paramref name="workingDir"/> and returns stdout.
    /// The subcommand and flags are passed via <see cref="ProcessStartInfo.ArgumentList"/> so no
    /// value is ever interpolated into a shell string.
    /// </summary>
    private static async Task<string> RunValidateAsync(string workingDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = TerraformBinary,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("validate");
        psi.ArgumentList.Add("-json");
        psi.ArgumentList.Add("-no-color");

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        // terraform validate exits non-zero when the configuration has errors, but it still emits
        // a well-formed JSON document describing those errors on stdout. We therefore rely on
        // parseability of stdout (below) rather than the exit code to decide runnable-vs-not; an
        // empty stdout with a non-zero exit means validate genuinely could not run.
        if (string.IsNullOrWhiteSpace(stdout))
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr)
                ? "terraform validate produced no output"
                : Truncate(stderr.Trim(), 500));
        }

        return stdout;
    }

    /// <summary>
    /// Parses <c>terraform validate -json</c> output into a <see cref="ValidateResult"/>. Pure and
    /// deterministic so it can be exercised in isolation by property tests
    /// (Requirements 19.2, 19.4, 19.5).
    /// </summary>
    internal static ValidateResult ParseValidateOutput(string stdout)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(stdout);
        }
        catch (JsonException ex)
        {
            // Unparseable output means validate could not produce a usable result: return a typed
            // error rather than malformed diagnostics (Requirement 19.5).
            return ValidateResult.Failed($"Could not parse terraform validate output: {ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;

            if (!root.TryGetProperty("diagnostics", out var diagnostics)
                || diagnostics.ValueKind != JsonValueKind.Array
                || diagnostics.GetArrayLength() == 0)
            {
                // No problems reported => empty diagnostics collection (Requirement 19.4).
                return ValidateResult.Clean();
            }

            var mapped = new List<ValidateDiagnostic>();
            foreach (var diagnostic in diagnostics.EnumerateArray())
            {
                mapped.Add(MapDiagnostic(diagnostic));
            }

            return ValidateResult.FromDiagnostics(mapped);
        }
    }

    /// <summary>
    /// Maps a single Terraform diagnostic to the frontend <c>Diagnostic</c> contract. Terraform
    /// ranges are 1-based; <c>line</c>/<c>column</c> alias the range start
    /// (<c>startLineNumber</c>/<c>startColumn</c>) (Requirement 19.2). Diagnostics without a range
    /// default to position (1, 1).
    /// </summary>
    private static ValidateDiagnostic MapDiagnostic(JsonElement diagnostic)
    {
        var severity = diagnostic.TryGetProperty("severity", out var sevEl) && sevEl.ValueKind == JsonValueKind.String
            ? NormalizeSeverity(sevEl.GetString())
            : "info";

        var summary = diagnostic.TryGetProperty("summary", out var sumEl) && sumEl.ValueKind == JsonValueKind.String
            ? sumEl.GetString() ?? string.Empty
            : string.Empty;

        var detail = diagnostic.TryGetProperty("detail", out var detEl) && detEl.ValueKind == JsonValueKind.String
            ? detEl.GetString()
            : null;

        var message = string.IsNullOrEmpty(detail) ? summary : $"{summary}: {detail}";

        var filename = string.Empty;
        var startLine = 1;
        var startColumn = 1;
        var endLine = 1;
        var endColumn = 1;

        if (diagnostic.TryGetProperty("range", out var range) && range.ValueKind == JsonValueKind.Object)
        {
            if (range.TryGetProperty("filename", out var fnEl) && fnEl.ValueKind == JsonValueKind.String)
                filename = fnEl.GetString() ?? string.Empty;

            if (range.TryGetProperty("start", out var start) && start.ValueKind == JsonValueKind.Object)
            {
                startLine = ReadPosition(start, "line", 1);
                startColumn = ReadPosition(start, "column", 1);
            }

            if (range.TryGetProperty("end", out var end) && end.ValueKind == JsonValueKind.Object)
            {
                endLine = ReadPosition(end, "line", startLine);
                endColumn = ReadPosition(end, "column", startColumn);
            }
            else
            {
                endLine = startLine;
                endColumn = startColumn;
            }
        }

        var path = filename.Replace('\\', '/');
        var uri = string.IsNullOrEmpty(path) ? string.Empty : $"file:///{path.TrimStart('/')}";

        return new ValidateDiagnostic(
            Uri: uri,
            Path: path,
            Severity: severity,
            Message: message,
            Source: DiagnosticSource,
            Line: startLine,
            Column: startColumn,
            StartLineNumber: startLine,
            StartColumn: startColumn,
            EndLineNumber: endLine,
            EndColumn: endColumn);
    }

    private static int ReadPosition(JsonElement position, string property, int fallback)
    {
        if (position.TryGetProperty(property, out var el)
            && el.ValueKind == JsonValueKind.Number
            && el.TryGetInt32(out var value)
            && value >= 1)
        {
            return value;
        }

        return fallback;
    }

    private static string NormalizeSeverity(string? severity) => severity?.ToLowerInvariant() switch
    {
        "error" => "error",
        "warning" => "warning",
        "info" => "info",
        "hint" => "hint",
        _ => "info"
    };

    private static string Truncate(string value, int max)
        => string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];
}
