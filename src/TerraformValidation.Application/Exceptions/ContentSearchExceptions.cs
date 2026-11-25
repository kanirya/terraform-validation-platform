namespace TerraformValidation.Application.Exceptions;

/// <summary>
/// Thrown when the content-search backend (the <c>ripgrep</c> binary) is not
/// installed or cannot be launched on the host. Controllers map this to
/// HTTP 503 (<c>{ error: "search-unavailable" }</c>) so the search panel can show
/// a "search unavailable" state instead of crashing.
/// </summary>
public class SearchUnavailableException : Exception
{
    public SearchUnavailableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// Thrown when the content-search backend fails with a real error (a non-zero,
/// non-"no-match" exit code). Controllers map this to HTTP 500 with the captured
/// error summary. Note: an exit code of 1 (no matches) is <em>not</em> an error and
/// is surfaced as an empty result list instead of this exception.
/// </summary>
public class ContentSearchException : Exception
{
    /// <summary>The process exit code that triggered the failure (>= 2).</summary>
    public int ExitCode { get; }

    public ContentSearchException(string message, int exitCode)
        : base(message)
    {
        ExitCode = exitCode;
    }
}
