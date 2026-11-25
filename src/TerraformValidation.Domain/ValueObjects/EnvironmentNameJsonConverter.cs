using System.Text.Json;
using System.Text.Json.Serialization;

namespace TerraformValidation.Domain.ValueObjects;

public class EnvironmentNameJsonConverter : JsonConverter<EnvironmentName>
{
    public override EnvironmentName? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString();
            return value is not null ? EnvironmentName.Parse(value) : null;
        }

        // Handle object format: {"value": "dev"}
        if (reader.TokenType == JsonTokenType.StartObject)
        {
            string? value = null;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject) break;
                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    var prop = reader.GetString();
                    reader.Read();
                    if (prop?.Equals("value", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        value = reader.GetString();
                    }
                }
            }
            return value is not null ? EnvironmentName.Parse(value) : null;
        }

        throw new JsonException($"Cannot convert token type {reader.TokenType} to EnvironmentName");
    }

    public override void Write(Utf8JsonWriter writer, EnvironmentName value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Value);
    }
}
