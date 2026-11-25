namespace TerraformValidation.Application.DTOs;

/// <summary>
/// The editor settings and panel layout exchanged with the frontend. The
/// <paramref name="Layout"/> is a panel-size map (e.g. <c>{"sidebar":260,"panel":200}</c>)
/// that the service (de)serializes to/from the entity's <c>LayoutJson</c> column.
/// </summary>
/// <param name="Theme">Editor color theme (e.g. <c>terraform-dark</c>).</param>
/// <param name="FontSize">Editor font size in pixels.</param>
/// <param name="TabSize">Number of spaces per tab.</param>
/// <param name="Keymap">Keymap: <c>default</c> | <c>vim</c> | <c>emacs</c>.</param>
/// <param name="Layout">Panel-size map keyed by panel name.</param>
public sealed record EditorSettingsDto(
    string Theme,
    int FontSize,
    int TabSize,
    string Keymap,
    Dictionary<string, double> Layout);
