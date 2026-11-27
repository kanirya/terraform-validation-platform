using System.Text.Json;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>Shared Terraform CLI knowledge used by every engine: error classification and version parsing.</summary>
public static class TerraformCli
{
    public static bool IsTransientError(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return false;
        var lower = stderr.ToLowerInvariant();
        return lower.Contains("connection reset")
            || lower.Contains("connection refused")
            || lower.Contains("tls handshake timeout")
            || lower.Contains("dial tcp")
            || lower.Contains("i/o timeout")
            || lower.Contains("temporary failure in name resolution")
            || lower.Contains("service unavailable")
            || lower.Contains("too many requests")
            || lower.Contains("could not connect to registry")
            || lower.Contains("failed to query available provider packages");
    }

    public static string ClassifyCliError(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return "UNKNOWN_ERROR";
        var lower = stderr.ToLowerInvariant();

        if (lower.Contains("accessdenied") || lower.Contains("access denied") || lower.Contains("unauthorizedoperation") ||
            lower.Contains("not authorized to perform") || lower.Contains("invalidclienttokenid") ||
            lower.Contains("security token included in the request is invalid") || lower.Contains("expiredtoken") ||
            lower.Contains("no valid credential sources"))
            return "IAM_PERMISSION_ERROR";
        if (lower.Contains("reference to undeclared") || lower.Contains("invalid reference") ||
            lower.Contains("unsupported attribute") || lower.Contains("no such resource") ||
            lower.Contains("resource not found") || lower.Contains("notfound"))
            return "RESOURCE_REFERENCE_ERROR";
        if (lower.Contains("failed to query available provider packages") || lower.Contains("invalid provider configuration") ||
            lower.Contains("provider registry") || lower.Contains("inconsistent dependency lock file") ||
            (lower.Contains("provider") && lower.Contains("authentication")))
            return "PROVIDER_CONFIG_ERROR";
        if (IsTransientError(stderr)) return "TRANSIENT_ERROR";
        return "CLI_ERROR";
    }

    /// <summary>Parses <c>terraform version -json</c>.</summary>
    public static (string? TerraformVersion, Dictionary<string, string> Providers) ParseVersionJson(string? json)
    {
        var providers = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(json)) return (null, providers);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var version = root.TryGetProperty("terraform_version", out var v) ? v.GetString() : null;
            if (root.TryGetProperty("provider_selections", out var selections) && selections.ValueKind == JsonValueKind.Object)
                foreach (var p in selections.EnumerateObject())
                    providers[p.Name] = p.Value.GetString() ?? "";
            return (version, providers);
        }
        catch (JsonException)
        {
            return (null, providers);
        }
    }

    /// <summary>
    /// Resolves a tfvars path given for a run to the matching file inside the working copy.
    /// Absolute paths must lie inside the source directory; relative paths are relative to it.
    /// Returns null when the file is outside the source directory or does not exist.
    /// </summary>
    public static string? ResolveVarFile(string? requested, string sourceDir, string workingDir)
    {
        if (string.IsNullOrWhiteSpace(requested)) return null;
        var source = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(Path.IsPathRooted(requested) ? requested : Path.Combine(source, requested));
        if (!full.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;
        var relative = Path.GetRelativePath(source, full);
        var inCopy = Path.Combine(workingDir, relative);
        return File.Exists(inCopy) ? relative : null;
    }
}
