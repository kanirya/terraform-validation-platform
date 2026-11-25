using System.Text.RegularExpressions;

namespace TerraformValidation.Domain.ValueObjects;

public static partial class SlugValidator
{
    private static readonly Regex SlugPattern = new(@"^[a-z0-9]([a-z0-9-]{1,48}[a-z0-9])?$", RegexOptions.Compiled);

    public static bool IsValid(string? slug)
        => !string.IsNullOrEmpty(slug)
           && slug.Length >= 3
           && slug.Length <= 50
           && SlugPattern.IsMatch(slug);
}
