namespace TerraformValidation.Infrastructure.Realtime;

/// <summary>
/// Assigns each participant a stable display color for their cursor and selection (AC 12.2, 12.3).
/// The color is a pure, deterministic function of the user id, so the same user is always shown in
/// the same color across sessions and API instances without any shared state.
/// </summary>
public static class PresenceColor
{
    // A qualitative palette with adequate contrast against both light and dark canvases.
    private static readonly string[] Palette =
    {
        "#E6194B", "#3CB44B", "#4363D8", "#F58231",
        "#911EB4", "#42D4F4", "#F032E6", "#BFEF45",
        "#469990", "#9A6324", "#800000", "#808000",
    };

    /// <summary>Returns the stable palette color for a participant.</summary>
    public static string ForUser(Guid userId)
    {
        // A non-negative, well-distributed index derived from the id's bytes.
        var bytes = userId.ToByteArray();
        int hash = 0;
        foreach (var b in bytes)
            hash = unchecked(hash * 31 + b);

        var index = (hash & int.MaxValue) % Palette.Length;
        return Palette[index];
    }
}
