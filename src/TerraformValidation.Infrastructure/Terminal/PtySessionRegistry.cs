using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Terminal;

/// <summary>
/// A lightweight, in-memory registry of live pseudo-terminal (PTY) sessions. It is runtime
/// state only (never persisted) and is the single source of truth for:
/// <list type="bullet">
///   <item>per-user concurrency counting (Requirement 4.7),</item>
///   <item>the optional command allow-list decision (Requirement 4.6), and</item>
///   <item>idle-sweep enumeration for the <c>ProcessReaperService</c> (Requirement 4.8, task 7.1).</item>
/// </list>
/// <para>
/// <b>API surface consumed by the reaper (task 7.1):</b>
/// <see cref="GetLiveSessions"/> returns a point-in-time snapshot of every live session
/// (each carrying <see cref="PtyLiveSession.LastActivityUtc"/>, <see cref="PtyLiveSession.CreatedUtc"/>,
/// and the <see cref="PtyLiveSession.Session"/> handle to dispose); <see cref="Touch(Guid)"/>
/// stamps a session as recently active when client I/O flows; and <see cref="Remove(Guid)"/>
/// evicts a session (the reaper calls this after disposing an idle session, though the
/// manager also self-removes on the session's <c>Exited</c> event so counts never leak).
/// </para>
/// </summary>
public sealed class PtySessionRegistry
{
    private static readonly char[] PathSeparators = { '/', '\\' };
    private static readonly string[] ExecutableExtensions = { ".exe", ".bat", ".cmd", ".com" };

    private readonly object _gate = new();
    private readonly Dictionary<Guid, PtyLiveSession> _sessions = new();
    private readonly TimeProvider _timeProvider;

    public PtySessionRegistry(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Registers a newly created session, atomically enforcing the per-user concurrency cap.
    /// </summary>
    /// <param name="session">The live PTY session to track.</param>
    /// <param name="userId">The owning user.</param>
    /// <param name="workspaceId">The workspace the session is scoped to.</param>
    /// <param name="maxConcurrentPerUser">The per-user concurrency cap to enforce.</param>
    /// <returns>The tracked <see cref="PtyLiveSession"/> record.</returns>
    /// <exception cref="PtySessionLimitExceededException">
    /// Thrown when the user already owns <paramref name="maxConcurrentPerUser"/> live sessions.
    /// </exception>
    public PtyLiveSession Register(
        IPtySession session,
        Guid userId,
        Guid workspaceId,
        int maxConcurrentPerUser)
    {
        ArgumentNullException.ThrowIfNull(session);
        var cap = Math.Max(1, maxConcurrentPerUser);

        lock (_gate)
        {
            var count = CountForUserNoLock(userId);
            if (count >= cap)
            {
                throw new PtySessionLimitExceededException(userId, cap);
            }

            var live = new PtyLiveSession(session, userId, workspaceId, _timeProvider.GetUtcNow());
            _sessions[session.SessionId] = live;
            return live;
        }
    }

    /// <summary>
    /// Removes a session from the registry so it no longer counts against the concurrency
    /// cap and is no longer swept by the reaper. Safe to call multiple times.
    /// </summary>
    /// <returns><c>true</c> if a session was removed; otherwise <c>false</c>.</returns>
    public bool Remove(Guid sessionId)
    {
        lock (_gate)
        {
            return _sessions.Remove(sessionId);
        }
    }

    /// <summary>
    /// Returns the number of currently live sessions owned by the given user
    /// (Requirement 4.7).
    /// </summary>
    public int ActiveSessionCount(Guid userId)
    {
        lock (_gate)
        {
            return CountForUserNoLock(userId);
        }
    }

    /// <summary>
    /// Marks the session as active as of now, resetting its idle clock. Called by the
    /// bridge whenever client input/output flows so the reaper does not reap active
    /// sessions. No-op if the session is not (or no longer) tracked.
    /// </summary>
    public void Touch(Guid sessionId)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var live))
            {
                live.Touch(_timeProvider.GetUtcNow());
            }
        }
    }

    /// <summary>
    /// Returns a point-in-time snapshot of all live sessions for the reaper to enumerate
    /// and idle-sweep. The returned list is a copy, so it is safe to iterate without
    /// holding the registry lock; each <see cref="PtyLiveSession"/> exposes the live
    /// activity timestamp and the session handle to dispose.
    /// </summary>
    public IReadOnlyList<PtyLiveSession> GetLiveSessions()
    {
        lock (_gate)
        {
            return _sessions.Values.ToArray();
        }
    }

    private int CountForUserNoLock(Guid userId)
    {
        var count = 0;
        foreach (var live in _sessions.Values)
        {
            if (live.UserId == userId)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Pure decision function for the optional command allow-list (Requirement 4.6):
    /// a command is permitted <b>iff</b> its base program is a member of the allow-list.
    /// A <c>null</c> or empty allow-list means "no restriction" and permits everything.
    /// When an allow-list is in effect, an empty/unparseable command line is rejected.
    /// <para>
    /// Comparison is by the command's <em>base program</em>: the first token of the command
    /// line (honoring a leading quoted path), reduced to its file name and compared
    /// case-insensitively with executable extensions (<c>.exe/.bat/.cmd/.com</c>) ignored on
    /// both sides. This is deliberately kept side-effect free for reuse and property testing.
    /// </para>
    /// </summary>
    /// <param name="allowList">The configured allow-list, or <c>null</c>/empty for no restriction.</param>
    /// <param name="commandLine">The full command line submitted by the client.</param>
    /// <returns><c>true</c> if the command may execute; otherwise <c>false</c>.</returns>
    public static bool IsCommandAllowed(IReadOnlyList<string>? allowList, string commandLine)
    {
        if (allowList is null || allowList.Count == 0)
        {
            // No allow-list configured: no restriction.
            return true;
        }

        var baseProgram = ExtractBaseProgram(commandLine);
        if (baseProgram is null)
        {
            // A restriction is in effect but there is no recognizable program to permit.
            return false;
        }

        var canonicalCommand = Canonicalize(baseProgram);
        foreach (var allowed in allowList)
        {
            if (string.IsNullOrWhiteSpace(allowed))
            {
                continue;
            }

            if (string.Equals(canonicalCommand, Canonicalize(allowed), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Extracts the base program token from a command line: the first whitespace-delimited
    /// token, or the contents of a leading quoted segment (so quoted paths containing spaces
    /// are handled). Returns <c>null</c> for an empty/whitespace command line.
    /// </summary>
    public static string? ExtractBaseProgram(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return null;
        }

        var span = commandLine.AsSpan().TrimStart();
        if (span.IsEmpty)
        {
            return null;
        }

        string firstToken;
        var first = span[0];
        if (first is '"' or '\'')
        {
            var closing = span[1..].IndexOf(first);
            firstToken = closing >= 0 ? span.Slice(1, closing).ToString() : span[1..].ToString();
        }
        else
        {
            var breakAt = -1;
            for (var i = 0; i < span.Length; i++)
            {
                if (char.IsWhiteSpace(span[i]))
                {
                    breakAt = i;
                    break;
                }
            }

            firstToken = breakAt >= 0 ? span[..breakAt].ToString() : span.ToString();
        }

        return string.IsNullOrEmpty(firstToken) ? null : firstToken;
    }

    /// <summary>
    /// Pure decision function for terminal path confinement (Requirements 20.3, 20.4):
    /// every path-like argument referenced by <paramref name="commandLine"/> must resolve
    /// inside <paramref name="workspaceDirectory"/> as judged by
    /// <see cref="IWorkspacePathResolver.TryResolvePath"/>. Absolute paths, parent-traversal
    /// (<c>..</c>), and mixed-separator escapes therefore fail; workspace-relative paths pass.
    /// <para>
    /// Only argument tokens that <em>look like</em> file-system paths are validated (a token
    /// containing a path separator, a rooted/absolute path, or a leading <c>~</c> home
    /// reference). Bare sub-commands, flags, and plain option values are ignored — a bareword
    /// filename with no separator already resolves within the workspace directory, so it is
    /// safe by construction. The leading program token is skipped (it is governed by
    /// <see cref="IsCommandAllowed"/> and located via <c>PATH</c>). The check is side-effect
    /// free for reuse and property testing.
    /// </para>
    /// </summary>
    /// <param name="workspaceDirectory">The confined workspace directory.</param>
    /// <param name="pathResolver">The resolver enforcing the traversal guard.</param>
    /// <param name="commandLine">The full command line submitted by the client.</param>
    /// <returns><c>true</c> when no referenced path escapes the workspace; otherwise <c>false</c>.</returns>
    public static bool AreReferencedPathsConfined(
        string workspaceDirectory,
        IWorkspacePathResolver pathResolver,
        string commandLine)
    {
        ArgumentNullException.ThrowIfNull(pathResolver);

        if (string.IsNullOrWhiteSpace(commandLine) || string.IsNullOrEmpty(workspaceDirectory))
        {
            return true;
        }

        var tokens = Tokenize(commandLine);

        // Skip the program token (index 0); validate the arguments that reference paths.
        for (var i = 1; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (!LooksLikePath(token))
            {
                continue;
            }

            var candidate = NormalizeHomeReference(token);
            if (!pathResolver.TryResolvePath(workspaceDirectory, candidate, out _, allowWorkspaceRoot: true))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Splits a command line into whitespace-delimited tokens, honoring single/double quoted
    /// segments (quotes are stripped) so paths containing spaces are treated as one token.
    /// </summary>
    private static List<string> Tokenize(string commandLine)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuote = false;
        var quoteChar = '\0';

        foreach (var ch in commandLine)
        {
            if (inQuote)
            {
                if (ch == quoteChar)
                {
                    inQuote = false;
                }
                else
                {
                    current.Append(ch);
                }
            }
            else if (ch is '"' or '\'')
            {
                inQuote = true;
                quoteChar = ch;
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    /// <summary>
    /// Heuristically decides whether an argument token references a file-system path worth
    /// confining: it contains a path separator, is a rooted/absolute path, or begins with a
    /// <c>~</c> home reference. Flags (leading <c>-</c>) and separator-free barewords are not
    /// treated as paths.
    /// </summary>
    private static bool LooksLikePath(string token)
    {
        if (string.IsNullOrEmpty(token) || token[0] == '-')
        {
            return false;
        }

        if (token[0] == '~')
        {
            return true;
        }

        if (token.IndexOfAny(PathSeparators) >= 0)
        {
            return true;
        }

        try
        {
            return Path.IsPathRooted(token);
        }
        catch (ArgumentException)
        {
            // A token with invalid path characters cannot denote a real path we can confine.
            return false;
        }
    }

    /// <summary>
    /// Rewrites a leading <c>~</c> home reference into a workspace-relative path. The terminal
    /// sandbox redirects <c>HOME</c>/<c>USERPROFILE</c> to the workspace directory, so <c>~</c>
    /// denotes the workspace root and <c>~/sub</c> denotes <c>sub</c> beneath it.
    /// </summary>
    private static string NormalizeHomeReference(string token)
    {
        if (token.Length == 0 || token[0] != '~')
        {
            return token;
        }

        var rest = token[1..];
        if (rest.Length > 0 && (rest[0] == '/' || rest[0] == '\\'))
        {
            rest = rest[1..];
        }

        return rest.Length == 0 ? "." : rest;
    }

    /// <summary>
    /// Reduces a program token or allow-list entry to a canonical comparison key: the file
    /// name (directory stripped, handling both <c>/</c> and <c>\</c> separators on any OS),
    /// with a trailing executable extension removed, lowercased.
    /// </summary>
    private static string Canonicalize(string token)
    {
        var name = token.Trim();

        var lastSeparator = name.LastIndexOfAny(PathSeparators);
        if (lastSeparator >= 0 && lastSeparator < name.Length - 1)
        {
            name = name[(lastSeparator + 1)..];
        }

        foreach (var ext in ExecutableExtensions)
        {
            if (name.Length > ext.Length && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^ext.Length];
                break;
            }
        }

        return name.ToLowerInvariant();
    }
}

/// <summary>
/// Runtime metadata for a single live PTY session. Exposes the identifying tuple plus the
/// activity/creation timestamps the reaper uses to decide when a session is idle, and the
/// underlying <see cref="IPtySession"/> handle so the reaper can dispose it.
/// </summary>
public sealed class PtyLiveSession
{
    private long _lastActivityUtcTicks;

    internal PtyLiveSession(IPtySession session, Guid userId, Guid workspaceId, DateTimeOffset createdUtc)
    {
        Session = session;
        SessionId = session.SessionId;
        UserId = userId;
        WorkspaceId = workspaceId;
        CreatedUtc = createdUtc;
        _lastActivityUtcTicks = createdUtc.UtcTicks;
    }

    /// <summary>The underlying session; dispose it to terminate the shell process.</summary>
    public IPtySession Session { get; }

    /// <summary>The unique identifier of the session.</summary>
    public Guid SessionId { get; }

    /// <summary>The user that owns the session.</summary>
    public Guid UserId { get; }

    /// <summary>The workspace the session is scoped to.</summary>
    public Guid WorkspaceId { get; }

    /// <summary>When the session was created (UTC).</summary>
    public DateTimeOffset CreatedUtc { get; }

    /// <summary>
    /// The most recent time client activity was observed on the session (UTC). The reaper
    /// terminates sessions whose elapsed time since this value exceeds the idle timeout.
    /// </summary>
    public DateTimeOffset LastActivityUtc =>
        new(Interlocked.Read(ref _lastActivityUtcTicks), TimeSpan.Zero);

    internal void Touch(DateTimeOffset now) =>
        Interlocked.Exchange(ref _lastActivityUtcTicks, now.UtcTicks);
}
