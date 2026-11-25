using System.Text.Json;
using System.Text.Json.Serialization;

namespace TerraformValidation.Application.Models;

public class TerraformResource
{
    [JsonPropertyName("address")]
    public string Address { get; set; } = null!;

    [JsonPropertyName("type")]
    public string Type { get; set; } = null!;

    [JsonPropertyName("name")]
    public string Name { get; set; } = null!;

    [JsonPropertyName("values")]
    public JsonElement? Values { get; set; }
}
