namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Performs server-side full-text content search across the files of a single
/// workspace, confined to that workspace's resolved directory.
/// <para>
/// Implementations back this search with <c>ripgrep</c>, passing the query as a
/// fixed argument (never interpolated into a shell string) and using the resolved
/// <see cref="Workspace_Directory"/> as the sole search root so results can never
/// escape the workspace.
/// </para>
/// </summary>
public interface IContentSearchService
{
    /// <summary>
    /// Searches the contents of files under <paramref name="workspaceDir"/> for
    /// <paramref name="query"/>, returning up to <paramref name="maxResults"/> matches.
    /// </summary>
    /// <param name="workspaceDir">
    /// The resolved workspace directory that bounds the search. All returned matches
    /// have paths that resolve within this directory.
    /// </param>
    /// <param name="query">The search text, matched against file contents.</param>
    /// <param name="maxResults">The maximum number of matches to return.</param>
    /// <param name="ct">A token to cancel the search.</param>
    /// <returns>
    /// A read-only list of <see cref="SearchMatch"/> records, one per matching line;
    /// an empty list when there are no matches.
    /// </returns>
    Task<IReadOnlyList<SearchMatch>> SearchAsync(
        string workspaceDir, string query, int maxResults, CancellationToken ct);
}

/// <summary>
/// A single content-search match. The <paramref name="Path"/> is always
/// workspace-relative, and <paramref name="Preview"/> is a non-null preview of the
/// matching line.
/// </summary>
/// <param name="Path">The workspace-relative path of the file containing the match.</param>
/// <param name="Line">The 1-based line number of the match.</param>
/// <param name="Column">The 1-based column number of the match.</param>
/// <param name="Preview">A preview of the matching line's text.</param>
public sealed record SearchMatch(string Path, int Line, int Column, string Preview);
