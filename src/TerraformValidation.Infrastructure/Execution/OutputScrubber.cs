using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Infrastructure.Execution;

/// <summary>
/// Removes secret values from text before it is logged, stored on a run, or returned by the API.
/// Two layers: exact replacement of every known secret value for the current run (sensitive
/// variables and AWS credentials), then pattern-based redaction of AWS key material
/// (<see cref="SanitizeHelper"/>).
/// </summary>
public sealed class OutputScrubber
{
    private const string Mask = "***";
    private const int MinSecretLength = 4;
    private readonly List<string> _secrets;

    public OutputScrubber(IEnumerable<string?> secretValues)
    {
        _secrets = secretValues
            .Where(v => !string.IsNullOrEmpty(v) && v!.Length >= MinSecretLength)
            .Select(v => v!)
            .Distinct(StringComparer.Ordinal)
            // Longest first so a secret that contains another secret is masked whole.
            .OrderByDescending(v => v.Length)
            .ToList();
    }

    public static OutputScrubber None { get; } = new(Array.Empty<string>());

    public string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var result = text;
        foreach (var secret in _secrets)
            result = result.Replace(secret, Mask, StringComparison.Ordinal);
        return SanitizeHelper.Sanitize(result);
    }
}
