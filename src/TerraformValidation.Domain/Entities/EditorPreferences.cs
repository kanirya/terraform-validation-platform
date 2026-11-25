namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Per-user editor settings and layout persistence for the VS Code-grade editor.
/// Exactly one row per user (UserId is unique).
/// </summary>
public class EditorPreferences
{
    public Guid Id { get; set; }

    /// <summary>Owning user. Unique — one preferences row per user.</summary>
    public Guid UserId { get; set; }

    // Editor settings (Requirement 11)
    public string Theme { get; set; } = "terraform-dark";
    public int FontSize { get; set; } = 14;
    public int TabSize { get; set; } = 2;

    /// <summary>Keymap: default | vim | emacs.</summary>
    public string Keymap { get; set; } = "default";

    // Layout (Requirement 9) — JSON-serialized panel size map, e.g. {"sidebar":260,"panel":200}
    public string LayoutJson { get; set; } = "{}";

    public DateTime UpdatedUtc { get; set; }
}
