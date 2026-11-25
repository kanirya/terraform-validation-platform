using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Exceptions;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Search;

/// <summary>
/// <see cref="IContentSearchService"/> backed by the <c>ripgrep</c> (<c>rg</c>) CLI.
/// <para>
/// The service shells out to <c>rg --json --max-count N -- &lt;query&gt; &lt;workspaceDir&gt;</c>.
/// The query is passed as a fixed positional argument via
/// <see cref="ProcessStartInfo.ArgumentList"/> (never interpolated into a shell
/// string) and a <c>--</c> terminator is used so a query beginning with <c>-</c>
/// can never be interpreted as a flag. The resolved workspace directory is the sole
/// search root, so results can never escape the workspace.
/// </para>
/// <para>
/// Exit-code mapping: a missing <c>rg</c> binary raises
/// <see cref="SearchUnavailableException"/> (controller → 503); exit code 1 (no
/// matches) yields an empty list; exit code &gt;= 2 raises
/// <see cref="ContentSearchException"/> (controller → 500).
/// </para>
/// </summary>
public sealed class RipgrepContentSearch : IContentSearchService
{
    private const string RipgrepBinary = "rg";

    private readonly SearchRuntimeConfig _config;
    private readonly ILogger<RipgrepContentSearch> _logger;

    public RipgrepContentSearch(
        IOptions<SearchRuntimeConfig> config,
        ILogger<RipgrepContentSearch> logger)
    {
        _config = config.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SearchMatch>> SearchAsync(
        string workspaceDir, string query, int maxResults, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(workspaceDir))
            throw new ArgumentException("Workspace directory must be provided.", nameof(workspaceDir));

        // Clamp the caller-provided cap to the configured maximum (and to a sane floor).
        var configuredMax = _config.MaxResults > 0 ? _config.MaxResults : int.MaxValue;
        var effectiveMax = Math.Max(1, Math.Min(maxResults <= 0 ? configuredMax : maxResults, configuredMax));

        // An empty query would make ripgrep match every line; treat it as "no results".
        if (string.IsNullOrEmpty(query))
            return Array.Empty<SearchMatch>();

        var psi = new ProcessStartInfo
        {
            FileName = RipgrepBinary,
            WorkingDirectory = workspaceDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // NOTE: each value is added as a discrete argument – the query is NEVER
        // concatenated into a shell command string, preventing command injection.
        psi.ArgumentList.Add("--json");
        psi.ArgumentList.Add("--max-count");
        psi.ArgumentList.Add(effectiveMax.ToString());
        psi.ArgumentList.Add("--");   // terminate flag parsing
        psi.ArgumentList.Add(query);  // fixed positional pattern argument
        psi.ArgumentList.Add(workspaceDir); // sole search root

        using var process = new Process { StartInfo = psi };

        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            // ripgrep is not installed / not on PATH.
            _logger.LogWarning(ex, "ripgrep (rg) binary could not be launched; content search is unavailable.");
            throw new SearchUnavailableException(
                "The 'rg' (ripgrep) binary is not installed or not on PATH.", ex);
        }
        catch (FileNotFoundException ex)
        {
            _logger.LogWarning(ex, "ripgrep (rg) binary was not found; content search is unavailable.");
            throw new SearchUnavailableException(
                "The 'rg' (ripgrep) binary is not installed or not on PATH.", ex);
        }

        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        var matches = new List<SearchMatch>(Math.Min(effectiveMax, 256));
        var reader = process.StandardOutput;
        var truncated = false;

        string? line;
        while ((line = await reader.ReadLineAsync(ct)) is not null)
        {
            var match = ParseMatchLine(line, workspaceDir);
            if (match is null)
                continue;

            matches.Add(match);
            if (matches.Count >= effectiveMax)
            {
                // Server-side truncation guard: stop consuming output once the cap is hit.
                truncated = true;
                break;
            }
        }

        if (truncated)
        {
            // We stopped reading early; make sure the child process is torn down.
            TryKill(process);
        }

        await process.WaitForExitAsync(ct);
        var exitCode = process.ExitCode;

        // ripgrep exit codes: 0 = matches found, 1 = no matches, >=2 = error.
        // When we truncated early the process may have been killed (non-standard exit
        // code); the results we already collected are valid, so ignore the code.
        if (!truncated && exitCode >= 2)
        {
            var stderr = (await stderrTask).Trim();
            _logger.LogError("ripgrep exited with code {ExitCode}: {Stderr}", exitCode, stderr);
            throw new ContentSearchException(
                $"ripgrep failed (exit code {exitCode}): {stderr}", exitCode);
        }

        return matches;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best-effort teardown; ignore failures.
        }
    }

    /// <summary>
    /// Parses a single line of <c>rg --json</c> output. Returns a workspace-relative
    /// <see cref="SearchMatch"/> for a record of <c>type == "match"</c>, or
    /// <c>null</c> for any other record type (<c>begin</c>, <c>end</c>, <c>context</c>,
    /// <c>summary</c>) or malformed line. Exposed for unit testing of the parser.
    /// </summary>
    public static SearchMatch? ParseMatchLine(string jsonLine, string workspaceDir)
    {
        if (string.IsNullOrWhiteSpace(jsonLine))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;

            if (!root.TryGetProperty("type", out var typeEl) ||
                typeEl.GetString() != "match")
                return null;

            if (!root.TryGetProperty("data", out var data))
                return null;

            // Path
            if (!data.TryGetProperty("path", out var pathEl) ||
                !pathEl.TryGetProperty("text", out var pathText))
                return null;

            var rawPath = pathText.GetString();
            if (string.IsNullOrEmpty(rawPath))
                return null;

            var relativePath = ToWorkspaceRelative(rawPath, workspaceDir);

            // Line number (1-based). Required for a match record.
            var line = data.TryGetProperty("line_number", out var lineEl) && lineEl.TryGetInt32(out var ln)
                ? ln
                : 0;

            // Column: 1-based, derived from the first submatch's 0-based byte offset.
            var column = 1;
            if (data.TryGetProperty("submatches", out var subs) &&
                subs.ValueKind == JsonValueKind.Array &&
                subs.GetArrayLength() > 0)
            {
                var first = subs[0];
                if (first.TryGetProperty("start", out var startEl) && startEl.TryGetInt32(out var start))
                    column = start + 1;
            }

            // Preview: the matching line's text, trailing newline trimmed. Never null.
            var preview = string.Empty;
            if (data.TryGetProperty("lines", out var lines) &&
                lines.TryGetProperty("text", out var linesText))
            {
                preview = linesText.GetString() ?? string.Empty;
                preview = preview.TrimEnd('\n', '\r');
            }

            return new SearchMatch(relativePath, line, column, preview);
        }
        catch (JsonException)
        {
            // Non-JSON or unexpected shape – skip the line rather than fail the search.
            return null;
        }
    }

    /// <summary>
    /// Normalizes a ripgrep-reported path to a workspace-relative path using forward
    /// slashes. Absolute paths (ripgrep echoes the search root) are made relative to
    /// <paramref name="workspaceDir"/>; already-relative paths are used as-is.
    /// </summary>
    private static string ToWorkspaceRelative(string rawPath, string workspaceDir)
    {
        string relative;
        if (Path.IsPathRooted(rawPath) && !string.IsNullOrEmpty(workspaceDir))
        {
            relative = Path.GetRelativePath(workspaceDir, rawPath);
        }
        else
        {
            // ripgrep may prefix relative paths with "./".
            relative = rawPath.StartsWith("./", StringComparison.Ordinal) ||
                       rawPath.StartsWith(".\\", StringComparison.Ordinal)
                ? rawPath[2..]
                : rawPath;
        }

        return relative.Replace('\\', '/');
    }
}
