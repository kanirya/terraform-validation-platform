namespace TerraformValidation.Application.Configuration;

/// <summary>
/// Runtime configuration for the VS Code-grade editor: terminal (PTY), language
/// server (LSP), and content search behavior. Bound from the "EditorRuntime"
/// configuration section.
/// </summary>
public class EditorRuntimeConfig
{
    public TerminalRuntimeConfig Terminal { get; set; } = new();
    public LspRuntimeConfig Lsp { get; set; } = new();
    public SearchRuntimeConfig Search { get; set; } = new();
}

/// <summary>
/// Configuration for integrated terminal (PTY) sessions.
/// </summary>
public class TerminalRuntimeConfig
{
    /// <summary>Maximum number of concurrent PTY sessions allowed per authenticated user (Requirement 4.7).</summary>
    public int MaxConcurrentPerUser { get; set; } = 3;

    /// <summary>Idle timeout in seconds after which an inactive PTY session is terminated (Requirement 4.8).</summary>
    public int IdleTimeoutSeconds { get; set; } = 900;

    /// <summary>
    /// Optional allow-list of base program names permitted in the terminal (Requirement 4.6).
    /// An empty or omitted list means no restriction.
    /// </summary>
    public string[] AllowList { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Default shell to spawn for a PTY session. When empty, the implementation
    /// selects a platform-appropriate default (e.g., PowerShell on Windows, bash on Unix).
    /// </summary>
    public string DefaultShell { get; set; } = string.Empty;
}

/// <summary>
/// Configuration for language server (LSP) sessions.
/// </summary>
public class LspRuntimeConfig
{
    /// <summary>Idle timeout in seconds after which an inactive LSP session is shut down (Requirement 4.8).</summary>
    public int IdleTimeoutSeconds { get; set; } = 1800;

    /// <summary>
    /// Maximum number of times a <c>terraform-ls</c> process may be (re)started within a rolling
    /// one-minute window per workspace. Bounds crash loops so a repeatedly failing language server
    /// cannot be respawned indefinitely (see Design → Error Handling → LSP process crash).
    /// </summary>
    public int MaxRestartsPerMinute { get; set; } = 5;
}

/// <summary>
/// Configuration for workspace content search.
/// </summary>
public class SearchRuntimeConfig
{
    /// <summary>Maximum number of content-search matches returned for a single query.</summary>
    public int MaxResults { get; set; } = 500;
}
