using System.Text.Json.Serialization;
using TerraformValidation.Domain.Exceptions;

namespace TerraformValidation.Domain.ValueObjects;

[JsonConverter(typeof(EnvironmentNameJsonConverter))]
public sealed record EnvironmentName
{
    public static readonly EnvironmentName Dev = new("dev");
    public static readonly EnvironmentName Qa = new("qa");
    public static readonly EnvironmentName Staging = new("staging");
    public static readonly EnvironmentName Prod = new("prod");

    public string Value { get; }

    private static readonly HashSet<string> ValidNames = new() { "dev", "qa", "staging", "prod" };

    private EnvironmentName(string value) => Value = value;

    public static EnvironmentName Parse(string value)
    {
        if (!ValidNames.Contains(value))
            throw new DomainValidationException(
                $"Invalid environment: '{value}'. Must be one of: {string.Join(", ", ValidNames)}");

        return new EnvironmentName(value);
    }

    public static bool TryParse(string value, out EnvironmentName? result)
    {
        if (ValidNames.Contains(value))
        {
            result = new EnvironmentName(value);
            return true;
        }

        result = null;
        return false;
    }

    public override string ToString() => Value;
}
