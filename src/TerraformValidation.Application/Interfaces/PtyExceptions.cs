namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Thrown by <see cref="IPtyProcessManager.CreateAsync"/> when a user already has the
/// maximum number of concurrent PTY sessions allowed by
/// <c>TerminalRuntimeConfig.MaxConcurrentPerUser</c> (Requirement 4.7). The WebSocket
/// bridge (task 10.1) maps this to a client-facing rejection frame / close status.
/// </summary>
public sealed class PtySessionLimitExceededException : Exception
{
    public PtySessionLimitExceededException(Guid userId, int maxConcurrentPerUser)
        : base($"Terminal session limit reached: user {userId} may have at most " +
               $"{maxConcurrentPerUser} concurrent terminal session(s). Close an existing " +
               "terminal before opening a new one.")
    {
        UserId = userId;
        MaxConcurrentPerUser = maxConcurrentPerUser;
    }

    /// <summary>The user that hit the concurrency cap.</summary>
    public Guid UserId { get; }

    /// <summary>The configured per-user concurrency cap.</summary>
    public int MaxConcurrentPerUser { get; }
}

/// <summary>
/// Thrown when a command submitted to a PTY session is rejected because its base program
/// is not a member of the configured command allow-list (Requirement 4.6). The message is
/// intentionally explanatory so the bridge can relay it verbatim to the terminal client.
/// </summary>
public sealed class CommandNotAllowedException : Exception
{
    public CommandNotAllowedException(string commandLine, string? baseProgram)
        : base(BuildMessage(baseProgram))
    {
        CommandLine = commandLine;
        BaseProgram = baseProgram;
    }

    /// <summary>The full command line that was rejected.</summary>
    public string CommandLine { get; }

    /// <summary>The base program extracted from <see cref="CommandLine"/>, if any.</summary>
    public string? BaseProgram { get; }

    private static string BuildMessage(string? baseProgram) =>
        baseProgram is null
            ? "Command rejected: an empty or unparseable command is not permitted while a command allow-list is in effect."
            : $"Command rejected: the program '{baseProgram}' is not on the allowed command list for this terminal.";
}
